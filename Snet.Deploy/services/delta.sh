set -euo pipefail
[ "$(id -un)" = "$user" ] && [ "$(realpath -m -- "$base")" = "$base" ] || exit 1
if [ -e "$base/.snet-lock" ] || [ -L "$base/.snet-lock" ]; then
    [ -f "$base/.snet-lock" ] && [ ! -L "$base/.snet-lock" ] || exit 1
    exec 9<"$base/.snet-lock"
    flock -s -w 5 9 || { echo "部署目录正在使用 / Deployment is busy" >&2; exit 1; }
fi
# 文件清单始终从独立输入通道读取，路径不会插入命令文本。
exec python3 -I - "$base" "$service" "$scope" "$user" "$preserve" "$operation" "$archive" "$digest" 3<&0 <<'PY'
import bisect, hashlib, json, os, re, signal, stat, sys, tempfile, zipfile

base, service, scope, user, preserve, operation, archive, digest = sys.argv[1:]
limit = 32 << 20
reserved = {'.snet-version', '.snet-files.json'}
directory_flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
file_flags = os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK

def require(ok):
    if not ok:
        sys.exit('文件清单、目录归属或内容已改变 / Invalid manifest, owner or file content')

def regular(path, parent=None):
    """禁止解析链接、FIFO 和特殊设备，校验对象与实际打开的文件一致。"""
    info = os.stat(path, dir_fd=parent, follow_symlinks=False)
    require(stat.S_ISREG(info.st_mode))
    handle = os.open(path, file_flags, dir_fd=parent)
    if not os.path.samestat(info, os.fstat(handle)):
        os.close(handle)
        require(False)
    return os.fdopen(handle, 'rb')

def get_root():
    """仅接受当前账户管理的版本链接，缺少当前版本表示首次发布。"""
    current = os.path.join(base, 'current')
    if not os.path.lexists(current):
        require(not os.path.lexists(base) or os.path.isdir(base))
        return None
    link = os.readlink(current)
    require(re.fullmatch(r'releases/[A-Za-z0-9][A-Za-z0-9_.+-]{0,95}', link))
    with regular(os.path.join(base, '.snet-service')) as marker:
        owner = marker.read(1024).decode().rstrip('\n')
        require(owner == f'{service}\n{scope} {user}')
    root = os.path.join(base, link)
    require(os.path.realpath(root) == root and os.path.isdir(root))
    tag = os.path.join(root, '.snet-version')
    if os.path.lexists(tag):
        with regular(tag) as version:
            require(re.fullmatch('releases/[0-9a-f]{32}', link) or
                    'releases/' + version.read(256).decode().rstrip('\n') == link)
    else:
        require(re.fullmatch('releases/[0-9a-f]{32}', link))
    return root

def transfer(source, size, output=None):
    """对本次实际读取的数据校验 SHA-256，无需把大文件装入内存。"""
    checksum = hashlib.sha256()
    while size:
        block = source.read(min(size, 256 * 1024))
        require(block)
        size -= len(block)
        checksum.update(block)
        if output is not None:
            output.write(block)
    require(not source.read(1))
    return checksum.hexdigest().upper()

def inventory(root, sizes):
    if root is None:
        return []
    result = []
    volume = 0
    # 不为每个长路径展开所有隐式父目录，按有序文件名检查类型冲突。
    paths = sorted(sizes)
    def fail(error):
        raise error
    for folder, dirs, files, parent in os.fwalk(root, onerror=fail):
        for leaf in dirs + files:
            path = os.path.join(folder, leaf)
            relative = os.path.relpath(path, root)
            info = os.stat(leaf, dir_fd=parent, follow_symlinks=False)
            require(path not in mounts)
            if stat.S_ISDIR(info.st_mode):
                require(relative not in sizes and relative not in reserved)
                continue
            prefix = relative + '/'
            index = bisect.bisect_left(paths, prefix)
            require(stat.S_ISREG(info.st_mode) and (index == len(paths) or not paths[index].startswith(prefix)))
            if relative in reserved:
                continue
            checksum = ''
            production = preserve == '1' and relative == 'appsettings.Production.json'
            if relative in sizes and (sizes[relative] == info.st_size or production):
                require(info.st_size <= 4 << 30)
                with regular(leaf, parent) as source:
                    checksum = transfer(source, info.st_size)
            row = [relative, info.st_size, checksum]
            volume += len(json.dumps(row)) + 2
            require(volume <= limit and len(result) < 100000)
            result.append(row)
    return result

def reused(root, parts):
    """逐级从已打开的目录解析，避免复用时跟随已被替换的父目录链接。"""
    require(root is not None)
    parent = os.open(root, directory_flags)
    try:
        path = root
        for part in parts[:-1]:
            path = os.path.join(path, part)
            require(path not in mounts)
            child = os.open(part, directory_flags, dir_fd=parent)
            os.close(parent)
            parent = child
        require(os.path.join(path, parts[-1]) not in mounts)
        return regular(parts[-1], parent)
    finally:
        os.close(parent)

def reconstruct(delta, output, root):
    """还原到独立 ZIP。所有条目与清单核验完成前不替换上传的临时文件。"""
    require(delta.getinfo('manifest.json').file_size <= limit)
    raw = delta.read('manifest.json')
    require(hashlib.sha256(raw).hexdigest().upper() == digest)
    rows = json.loads(raw)
    require(isinstance(rows, list) and 0 < len(rows) <= 100000)
    expected = []
    names = set()
    total = 0
    for index, row in enumerate(rows):
        name, size, checksum, reuse = row['Path'], row['Bytes'], row['Hash'], row['Reuse']
        folder = name.endswith('/')
        key = name[:-1] if folder else name
        parts = key.split('/')
        require(key not in names and parts[0] not in reserved and '\\' not in key and '\0' not in key
                and all(part not in ('', '.', '..') for part in parts))
        names.add(key)
        require(type(reuse) is bool and type(size) is int and 0 <= size <= 4 << 30)
        total += size
        require(total <= 8 << 30)
        if folder:
            require(not reuse and not checksum and size == 0)
            output.writestr(name, b'')
            continue
        payload = f'data/{index}'
        if not reuse:
            expected.append(payload)
            require(delta.getinfo(payload).file_size == size)
        with (reused(root, parts) if reuse else delta.open(payload)) as source:
            with output.open(name, 'w', force_zip64=size >= 1 << 30) as target:
                require(transfer(source, size, target) == checksum)
    require(delta.namelist() == expected + ['manifest.json'])

def restore(root):
    def abort(signum, frame):
        sys.exit(128 + signum)
    for sig in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT):
        signal.signal(sig, abort)
    temporary = None
    try:
        with regular(archive) as uploaded, zipfile.ZipFile(uploaded) as delta:
            before = os.fstat(uploaded.fileno())
            require(before.st_uid == os.getuid() and before.st_nlink == 1)
            with tempfile.NamedTemporaryFile(dir=os.path.dirname(archive), delete=False) as stream:
                temporary = stream.name
                with zipfile.ZipFile(stream, 'w', zipfile.ZIP_DEFLATED, compresslevel=1) as output:
                    reconstruct(delta, output, root)
        require(os.path.samestat(before, os.lstat(archive)))
        os.replace(temporary, archive)
        temporary = None
    finally:
        if temporary:
            os.unlink(temporary)

if operation == 'inspect':
    with os.fdopen(3, 'rb') as channel:
        request = channel.readline(limit + 2)
    require(request.endswith(b'\n') and len(request) <= limit + 1)
    sizes = json.loads(request)
    require(isinstance(sizes, dict) and len(sizes) <= 100000)
root = get_root()
mounts = set()
with open('/proc/self/mountinfo', 'rb') as mountinfo:
    for line in mountinfo:
        raw = re.sub(rb'\\([0-7]{3})', lambda match: bytes([int(match[1], 8)]), line.split()[4])
        mounts.add(os.fsdecode(raw))
require(root not in mounts)
if operation == 'inspect':
    print(json.dumps(inventory(root, sizes), separators=(',', ':')))
elif operation == 'restore':
    restore(root)
    print('SNET_DELTA_READY')
else:
    require(False)
PY
