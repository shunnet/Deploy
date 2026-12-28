set -eu
if ! command -v python3 >/dev/null 2>&1; then
    echo SNET_NO_PYTHON
    exit 0
fi
# 仅在服务器本地读取普通文件，不调用外部解压命令，也不执行包中的程序。
exec python3 -I -S - "$encoded_path" "$encoded_destination" <<'PY'
import base64
import bz2
import ctypes as c
import errno
import gzip
import lzma
import os
import resource
import shutil
import signal
import stat
import sys
import tarfile
import tempfile
import zipfile
import zlib

BLOCK = 256 * 1024
RESERVE = 64 << 20
MAX_ENTRIES = 100000


def stop(code):
    """只向客户端返回固定状态，不将包内数据写入日志。"""
    print("SNET_" + code)
    raise SystemExit


def parts_of(encoded):
    path = base64.b64decode(encoded, validate=True).decode("utf-8")
    parts = path.split("/")
    if len(parts) < 3 or parts[0] or any(p in ("", ".", "..") for p in parts[1:]):
        stop("UNSAFE")
    return parts[1:]


def open_parent(parts):
    """固定父目录句柄，不沿途跟随符号链接。"""
    flags = os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW
    parent = os.open("/", flags)
    try:
        for part in parts:
            child = os.open(part, flags, dir_fd=parent)
            os.close(parent)
            parent = child
        os.fchdir(parent)
    finally:
        os.close(parent)


def member_path(name, directory):
    """允许 tar 常用的 ./ 前缀，禁止跨目录、不可显示的名字及过深层级。"""
    if not name or name.startswith("/") or "\\" in name or "\ufffd" in name:
        stop("UNSAFE")
    parts = [p for p in name.split("/") if p not in ("", ".")]
    if (not parts and not directory) or len(parts) > 128:
        stop("UNSAFE")
    for part in parts:
        if (part == ".." or not part.strip() or len(part.encode("utf-8")) > 255
                or any(ord(ch) < 32 or 127 <= ord(ch) < 160 for ch in part)):
            stop("UNSAFE")
    if parts and len(parts[0]) >= 2 and parts[0][1] == ":":
        stop("UNSAFE")
    return "/".join(parts)


def stream(reader):
    while chunk := reader.read(BLOCK):
        yield chunk


def read_zip(source, write):
    with zipfile.ZipFile(source) as archive:
        for entry in archive.infolist():
            if entry.flag_bits & 1:
                stop("INVALID")
            kind = stat.S_IFMT(entry.external_attr >> 16)
            if kind not in (0, stat.S_IFREG, stat.S_IFDIR) or entry.orig_filename != entry.filename:
                stop("UNSAFE")
            directory = entry.is_dir() or kind == stat.S_IFDIR
            with archive.open(entry) as reader:
                write(entry.filename, directory, stream(reader), entry.file_size, entry.external_attr >> 16)


def read_tar(source, write):
    with tarfile.open(fileobj=source, mode="r|") as archive:
        for entry in archive:
            if not entry.isdir() and not entry.isreg():
                stop("UNSAFE")
            if entry.isdir():
                write(entry.name, True, (), 0, 0)
            else:
                with archive.extractfile(entry) as reader:
                    write(entry.name, False, stream(reader), entry.size, entry.mode)


def read_native(source, name, write):
    """只启用所选格式的 libarchive 解码器，所有落盘仍由统一写入函数负责。"""
    try:
        lib = c.CDLL("libarchive.so.13")
    except OSError:
        stop("NO_LIBARCHIVE")

    ptr, text, integer = c.c_void_p, c.c_char_p, c.c_int

    def bind(symbol, result, *args):
        fn = getattr(lib, "archive_" + symbol, None)
        if fn is None:
            stop("NO_LIBARCHIVE")
        fn.argtypes, fn.restype = args, result
        return fn

    next_entry = bind("read_next_header", integer, ptr, c.POINTER(ptr))
    get_name = bind("entry_pathname_utf8", text, ptr)
    symlink = bind("entry_symlink", text, ptr)
    hardlink = bind("entry_hardlink", text, ptr)
    mode = bind("entry_mode", c.c_uint, ptr)
    size = bind("entry_size", c.c_int64, ptr)
    encrypted = bind("entry_is_encrypted", integer, ptr)
    read_data = bind("read_data", c.c_ssize_t, ptr, ptr, c.c_size_t)
    release = bind("read_free", integer, ptr)
    buffer = c.create_string_buffer(BLOCK)
    archive = bind("read_new", ptr)()
    if not archive:
        stop("LIMIT")

    def chunks():
        while True:
            length = read_data(archive, buffer, BLOCK)
            if length < 0:
                stop("INVALID")
            if not length:
                break
            yield buffer[:length]

    try:
        lower = name.lower()
        raw = False
        if lower.endswith(".rar"):
            formats = ("format_rar", "format_rar5")
        elif lower.endswith(".7z"):
            formats = ("format_7zip",)
        else:
            raw = not lower.endswith((".tar.zst", ".tzst"))
            formats = ("filter_zstd", "format_raw" if raw else "format_tar")
        for kind in formats:
            if bind("read_support_" + kind, integer, ptr)(archive) != 0:
                stop("NO_LIBARCHIVE")
        if bind("read_open_fd", integer, ptr, integer, c.c_size_t)(archive, source.fileno(), BLOCK) != 0:
            stop("INVALID")
        if raw and bind("filter_count", integer, ptr)(archive) < 2:
            stop("INVALID")
        entry = ptr()
        while True:
            status = next_entry(archive, c.byref(entry))
            if status == 1:
                break
            if status != 0 or encrypted(entry):
                stop("INVALID")
            flags = mode(entry)
            if symlink(entry) is not None or hardlink(entry) is not None or not (stat.S_ISDIR(flags) or stat.S_ISREG(flags)):
                stop("UNSAFE")
            path = name[:-4] if raw else (get_name(entry) or b"").decode("utf-8")
            write(path, stat.S_ISDIR(flags), chunks(), None if raw else size(entry), flags)
    finally:
        release(archive)


def unpack(source, name, write):
    lower = name.lower()
    if lower.endswith(".zip"):
        read_zip(source, write)
    elif lower.endswith(".tar"):
        read_tar(source, write)
    elif lower.endswith((".7z", ".rar", ".zst", ".tzst")):
        read_native(source, name, write)
    else:
        codec = {".gz": gzip.open, ".tgz": gzip.open, ".bz2": bz2.open, ".tbz": bz2.open,
                 ".tbz2": bz2.open, ".xz": lzma.open, ".txz": lzma.open, ".lzma": lzma.open}
        stem, suffix = os.path.splitext(name)
        if suffix.lower() not in codec or not os.fstat(source.fileno()).st_size:
            stop("INVALID")
        with codec[suffix.lower()](source, "rb") as reader:
            if lower.endswith((".tar.gz", ".tar.bz2", ".tar.xz", ".tar.lzma", ".tgz", ".tbz2", ".tbz", ".txz")):
                read_tar(reader, write)
                # 读到流末尾，检查压缩层的尾部校验值。
                for _ in stream(reader):
                    pass
            else:
                write(stem, False, stream(reader), None, 0)


def extract(source, name, destination, path_bytes):
    """先写私有临时目录，成功后用 RENAME_NOREPLACE 一次性发布，失败不覆盖已有内容。"""
    original = os.fstat(source.fileno())
    if not stat.S_ISREG(original.st_mode):
        stop("UNSAFE")
    remaining = min(shutil.disk_usage(".").free - RESERVE, max(8 << 30, original.st_size * 200), 256 << 30)
    entries = 0
    stage = os.path.basename(tempfile.mkdtemp(prefix=".snet-extract-", dir="."))
    created = os.lstat(stage)
    if not stat.S_ISDIR(created.st_mode) or created.st_uid != os.geteuid() or created.st_mode & 0o077:
        stop("UNSAFE")

    def write(member, directory, data, expected, mode):
        nonlocal remaining, entries
        entries += 1
        if entries > MAX_ENTRIES or remaining < 0 or expected is not None and expected > remaining:
            stop("LIMIT")
        path = member_path(member, directory)
        if not path:
            return
        if path_bytes + len(path.encode("utf-8")) >= 4096:
            stop("UNSAFE")
        parent = path if directory else os.path.dirname(path)
        if parent:
            os.makedirs(parent, mode=0o700, exist_ok=True)
        if directory:
            return
        count = 0
        with open(path, "xb") as dest:
            for chunk in data:
                remaining -= len(chunk)
                count += len(chunk)
                if remaining < 0 or (count % (16 << 20) < len(chunk) and shutil.disk_usage(".").free < RESERVE):
                    stop("LIMIT")
                dest.write(chunk)
            if expected is not None and count != expected:
                stop("INVALID")
            if mode & 0o100:
                os.fchmod(dest.fileno(), 0o700)

    try:
        # 固定工作目录，避免共享父目录中的重命名将写入引向其他路径。
        flags = os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW
        parent_fd = os.open(".", flags)
        try:
            stage_fd = os.open(stage, flags)
            try:
                if not os.path.samestat(created, os.fstat(stage_fd)):
                    stop("UNSAFE")
                os.fchdir(stage_fd)
                unpack(source, name, write)
            finally:
                os.close(stage_fd)
        finally:
            os.fchdir(parent_fd)
            os.close(parent_fd)
        if not os.path.samestat(created, os.lstat(stage)):
            stop("CHANGED")
        current = os.lstat(name)
        if (not os.path.samestat(original, current) or original.st_size != current.st_size
                or original.st_mtime_ns != current.st_mtime_ns):
            stop("CHANGED")
        rename = c.CDLL(None, use_errno=True).renameat2
        rename.argtypes = [c.c_int, c.c_char_p, c.c_int, c.c_char_p, c.c_uint]
        if rename(-100, os.fsencode(stage), -100, os.fsencode(destination), 1) != 0:
            if c.get_errno() == errno.EEXIST:
                stop("EXISTS")
            raise OSError(c.get_errno(), "rename")
        stage = None
    finally:
        if stage is not None and os.path.lexists(stage) and os.path.samestat(created, os.lstat(stage)):
            shutil.rmtree(stage)


def interrupted(signum, frame):
    raise InterruptedError


try:
    os.umask(0o077)
    for sig in (signal.SIGHUP, signal.SIGTERM, signal.SIGINT, signal.SIGALRM):
        signal.signal(sig, interrupted)
    signal.alarm(1790)
    resource.setrlimit(resource.RLIMIT_AS, (1 << 30, 1 << 30))
    source_path, target_path = map(parts_of, sys.argv[1:3])
    if source_path[:-1] != target_path[:-1] or source_path == target_path:
        stop("UNSAFE")
    open_parent(source_path[:-1])
    name, destination = source_path[-1], target_path[-1]
    if os.path.lexists(destination):
        stop("EXISTS")
    if not stat.S_ISREG(os.lstat(name).st_mode):
        stop("UNSAFE")
    with os.fdopen(os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as source:
        extract(source, name, destination, len("/".join(target_path).encode("utf-8")) + 2)
except PermissionError:
    stop("DENIED")
except (FileExistsError, NotADirectoryError, IsADirectoryError):
    stop("DUPLICATE")
except MemoryError:
    stop("LIMIT")
except OSError as exc:
    if exc.errno in (errno.ENOSPC, errno.EDQUOT, errno.ENOMEM):
        stop("LIMIT")
    if exc.errno == errno.EROFS:
        stop("DENIED")
    if exc.errno is None and not isinstance(exc, InterruptedError):
        stop("INVALID")
    stop("IO")
except (ValueError, EOFError, RuntimeError, zipfile.BadZipFile, tarfile.TarError, zlib.error, lzma.LZMAError):
    stop("INVALID")
print("SNET_EXTRACTED")
PY
