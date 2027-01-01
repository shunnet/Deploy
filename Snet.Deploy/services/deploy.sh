set -euo pipefail
export LC_ALL=C
export PATH="$PATH:/usr/share/dotnet:/usr/local/share/dotnet:$HOME/.dotnet"
die() { echo "$*" >&2; exit 1; }
[ "$(id -un)" = "$user" ] || die "用户不匹配 / Wrong SSH user"
[ "$(realpath -m "$base")" = "$base" ] || die "目录不能经过软链接 / Invalid destination path"
scope=${scope:-system}
unit=/etc/systemd/system/$service.service
other="$HOME/.config/systemd/user/$service.service"
user_line=User=$user
target=multi-user.target
if [ "$scope" = user ]; then
    system="$unit"
    unit="$other"
    other="$system"
    user_line=""
    target=default.target
    systemctl --user show-environment >/dev/null || die "用户级 systemd 不可用 / User systemd unavailable"
fi
unitDir=${unit%/*}
marker="# Snet.Deploy $base $user"
snapshot="$unitDir/.snet-$service.previous"
serviceLock="$unitDir/.snet-$service.lock"
journal="$unitDir/.snet-$service.transaction"
receipt="$unitDir/.snet-$service.receipt"
ctl() { if [ "$scope" = user ]; then systemctl --user "$@"; else systemctl "$@"; fi; }
declare -F elevate >/dev/null || elevate() { sudo -n "$@"; }
manage() { if [ "$scope" = user ]; then ctl "$@"; else elevate systemctl "$@"; fi; }
admin() { if [ "$scope" = user ]; then "$@"; else elevate "$@"; fi; }

verify_running() {
# A 200 response from a stale listener or a crash loop must not be considered success.
local restart_count=0
if [ "$action" = diagnose ]; then
    # A stable service may have recovered before this read-only observation began.
    restart_count=$(ctl show -p NRestarts --value "$service.service")
    [[ "$restart_count" =~ ^[0-9]+$ ]] || die "无法读取重启次数 / Missing restart count"
fi
pid=$(ctl show -p MainPID --value "$service.service")
[[ "$pid" =~ ^[1-9][0-9]*$ ]] || die "无法读取服务进程 / Missing service PID"
check_running() {
    ctl is-active --quiet "$service.service" &&
        [ "$(ctl show -p MainPID --value "$service.service")" = "$pid" ] &&
        [ "$(ctl show -p NRestarts --value "$service.service")" = "$restart_count" ] ||
        die "服务未稳定运行或发生重启 / Service failed or restarted"
}
sleep 3
check_running
if [ -n "$health" ]; then
    python3 - "$health" "$pid" <<'PY'
import http.client,sys,time,urllib.parse,os,pathlib
u=urllib.parse.urlsplit(sys.argv[1])
if u.scheme not in ('http','https') or u.hostname not in ('localhost','127.0.0.1') or u.port == 0:
    sys.exit('Invalid loopback health URL')
proc=pathlib.Path('/proc')/sys.argv[2]
def owns_connection(conn):
    # Check the exact server endpoint of this loopback connection against
    # the dotnet process. A different service on the same host cannot satisfy the probe.
    client_port=conn.sock.getsockname()[1]
    server_port=conn.sock.getpeername()[1]
    sockets=set()
    for fd in (proc/'fd').iterdir():
        try: sockets.add(os.readlink(fd))
        except FileNotFoundError: pass
    for table in ('tcp','tcp6'):
        path=proc/'net'/table
        if not path.exists(): continue
        for row in path.read_text().splitlines()[1:]:
            fields=row.split()
            if (int(fields[1].split(':')[-1],16)==server_port and int(fields[2].split(':')[-1],16)==client_port
                    and 'socket:['+fields[9]+']' in sockets):
                return True
    return False
last_status=None
for i in range(5):
    conn=(http.client.HTTPSConnection if u.scheme=="https" else http.client.HTTPConnection)(u.hostname,u.port,timeout=5)
    try:
        conn.connect()
        for attempt in range(10):
            if owns_connection(conn): break
            time.sleep(0.05)
        else:
            sys.exit('HTTP listener does not belong to the service process')
        conn.request('GET',u.path or '/')
        last_status=conn.getresponse().status
        if 200 <= last_status < 300:
            print(f'本机健康检查通过 / Loopback health check passed: HTTP {last_status}')
            break
    except (OSError,http.client.HTTPException): pass
    finally: conn.close()
    if i < 4: time.sleep(1)
else:
    result=f'HTTP {last_status}' if last_status else '无响应 / No response'
    hint='请检查健康接口的访问策略 / Check health endpoint access policy' if last_status in (401,403) else '需要返回 2xx / Expected 2xx'
    sys.exit(f'HTTP 健康检查失败 / HTTP health check failed: {result} · {hint}')
PY
fi
check_running
}

# Preflight must not create directories, ownership files or systemd units.
check_parent() {
    local parent=$1
    while [ ! -e "$parent" ]; do parent=$(dirname -- "$parent"); done
    [ -d "$parent" ] && [ -w "$parent" ] && [ -x "$parent" ] ||
        die "父目录不可写 / Parent is not writable: $parent"
}
owned_unit() {
    [ -f "$1" ] && [ ! -L "$1" ] && [ "$(head -n 1 "$1")" = "$marker" ] &&
        grep -Fxq "WorkingDirectory=$base/current" "$1" && grep -Fxq "WantedBy=$target" "$1" &&
        { if [ "$scope" = system ]; then grep -Fxq "$user_line" "$1"; else ! grep -q '^User=' "$1"; fi; }
}
valid_release() {
    local path="$base/${2:-$1}"
    local tag="$path/.snet-version"
    [[ "$1" =~ ^releases/[A-Za-z0-9][A-Za-z0-9_.+-]{0,95}$ ]] &&
        [ -d "$path" ] && [ ! -L "$path" ] && [ ! -L "$tag" ] &&
        { [ ! -e "$tag" ] || [ -f "$tag" ]; } || return 1
    # Legacy GUID releases may have no metadata, or carry a separate version number.
    [[ "$1" =~ ^releases/[0-9a-f]{32}$ ]] || { [ -f "$tag" ] && [ "releases/$(head -c 256 "$tag")" = "$1" ]; }
}
check_ownership() {
    local owner active path
    [ "$(realpath -m "$base")" = "$base" ] || die "目录已改变 / Destination changed"
    for path in "$unit" "$snapshot" "$serviceLock" "$journal" "$receipt" "$base/.snet-service" "$base/.snet-lock"; do
        [ ! -L "$path" ] && { [ ! -e "$path" ] || [ -f "$path" ]; } ||
            die "控制文件必须是普通文件 / Invalid control file: $path"
    done
    if [ -f "$journal" ] && [[ "$action" != inspect && "$action" != recover && "$action" != diagnose ]]; then
        die "上次操作未完成，请先检查恢复 / Unfinished transaction, inspect before making changes"
    fi
    if [ -f "$other" ] && [ "$(head -n 1 "$other")" = "$marker" ]; then
        die "服务属于另一 systemd 范围，请先迁移 / Service already belongs to another systemd scope"
    fi
    if [ -f "$snapshot" ]; then
        owned_unit "$snapshot" || die "服务快照归属不符 / Snapshot owner mismatch"
    fi
    if [ -f "$unit" ]; then
        owned_unit "$unit" || die "已有非本项目服务 / Unit owner mismatch"
        active=$(ctl show -p FragmentPath --value "$service.service")
        [ "$active" = "$unit" ] || die "systemd 已载入其他单元 / Unexpected systemd fragment"
    elif [ "$action" = manage ] || [ "$action" = rollback ] || [ "$action" = diagnose ]; then
        die "尚无本工具部署的服务 / No managed unit"
    else
        [ "$(ctl show -p LoadState --value "$service.service")" = not-found ] ||
            die "存在同名服务或无法检查 / Unit exists or cannot be checked"
    fi
    # A malformed receipt must not be silently replaced by a direct write
    # that skipped the UI's read-only inspection.
    if [ ! -f "$journal" ] && [[ "$action" != inspect && "$action" != diagnose ]]; then
        check_head
    fi
    if [ ! -d "$base" ]; then
        [ ! -e "$base" ] && [ ! -e "$unit" ] || die "服务目录缺失 / Missing service directory"
        return
    fi
    [ -r "$base" ] && [ -w "$base" ] && [ -x "$base" ] || die "无法访问目标目录 / Destination is not accessible"
    [ ! -L "$base/releases" ] && { [ ! -e "$base/releases" ] || [ -d "$base/releases" ]; } ||
        die "版本目录无效 / Invalid releases directory"
    for path in "$base/current" "$base/previous"; do
        if [ -L "$path" ]; then
            valid_release "$(readlink -- "$path")" || die "版本链接无效 / Invalid release link"
        elif [ -e "$path" ]; then
            die "版本路径并非链接 / Expected a release symlink"
        fi
    done
    if [ -f "$base/.snet-service" ]; then
        owner=$(cat "$base/.snet-service")
        # A legacy one-line marker is accepted only with the matching original unit or an empty deployment.
        if [ "$owner" = "$service" ]; then
            [ -f "$unit" ] || [ ! -L "$base/current" ] || die "旧版目录归属不明确 / Unverified legacy owner"
        elif [ "$owner" != "$service"$'\n'"$scope $user" ]; then
            die "目录已属于其他服务、账户或范围 / Destination owner mismatch"
        fi
    else
        [ ! -e "$unit" ] && [ -z "$(find "$base" -mindepth 1 -maxdepth 1 ! -name .snet-lock -print -quit)" ] ||
            die "请指定独立空目录 / Choose a dedicated empty directory"
    fi
    if [ ! -f "$journal" ]; then
        if [ -L "$base/current" ]; then
            [ -f "$unit" ] && [ "$(readlink "$base/current")" != "$(readlink "$base/previous" || true)" ] ||
                die "服务和版本链接不一致 / Inconsistent unit or release links"
        elif [ -f "$unit" ] || [ -L "$base/previous" ]; then
            die "当前版本缺失 / Missing current release"
        fi
    fi
}

# A query failure must never be interpreted as "the old service was stopped".
stopped() {
    local state
    state=$(ctl show -p ActiveState --value "$service.service") || return 1
    [[ "$state" = inactive || "$state" = failed ]]
}
read_original_state() {
    local state
    state=$(ctl show -p UnitFileState --value "$service.service") || die "无法确认原服务自启状态 / Cannot determine original startup state"
    case "$state" in
        enabled) wasEnabled=1 ;;
        disabled) wasEnabled=0 ;;
        *) die "无法确认原服务自启状态 / Cannot determine original startup state" ;;
    esac
    state=$(ctl show -p ActiveState --value "$service.service") || die "原服务状态无法读取 / Cannot determine original service state"
    case "$state" in
        active) wasActive=1 ;;
        inactive|failed) wasActive=0 ;;
        *) die "原服务状态不稳定或无法读取 / Cannot determine original service state" ;;
    esac
}
stop_original() {
    if [ -f "$unit" ]; then read_original_state; fi
    if [ "$same" != 1 ] && [ -n "$old" ] && [ -f "$work/old" ]; then
        local startup=disable
        if [ "$wasEnabled" = 1 ]; then startup=enable; fi
        sed '/^# Snet\.Release /d; /^# Snet\.Enable /d' "$work/old" > "$work/history"
        printf '# Snet.Release %s\n# Snet.Enable %s\n' "$old" "$startup" >> "$work/history"
    fi
    begin_transaction
    [ -f "$unit" ] || return 0
    manage stop "$service.service"
    stopped || die "服务未停止 / Service did not stop"
}

# Replace symlinks atomically; never follow a directory-valued link.
switch_link() {
    if [ -n "$1" ]; then
        ln -s -- "$1" ".next-$id" && mv -Tf ".next-$id" "$2"
    else
        rm -f -- "$2"
    fi
}
restore_file() {
    if [ -f "$1" ]; then install_atomic "$1" "$2"; else admin rm -f -- "$2"; fi
}
# A fixed version may still be current or previous. Exchange the two directories
# in a single filesystem operation so either name remains valid at all times.
move_release() {
    python3 - "$1" "$2" "$3" <<'PY'
import ctypes, os, sys
source, target, replace = sys.argv[1:]
rename = ctypes.CDLL(None, use_errno=True).renameat2
flags = 2 if replace == '1' else 1  # RENAME_EXCHANGE or RENAME_NOREPLACE
if rename(-100, os.fsencode(source), -100, os.fsencode(target), flags):
    error = ctypes.get_errno()
    raise OSError(error, os.strerror(error), target)
PY
}
resume_original() {
    if [ "$wasActive" = 1 ] && ! ctl is-active --quiet "$service.service"; then
        manage start "$service.service" && ctl is-active --quiet "$service.service"
    fi
}
recover() {
    local failed=0
    echo "验证未完成，尝试恢复 / Attempting recovery" >&2
    # Failure before the swap leaves the original tree and unit untouched.
    if [ "$phase" = copying ]; then resume_original || return 1; return 0; fi
    if [ "$phase" = switching ] && [ -f "$unit" ]; then
        manage stop "$service.service" && stopped || return 1
        manage disable "$service.service" || failed=1
    fi
    # Check the actual inode, including a signal arriving just after renameat2.
    if [ "$action" = deploy ]; then
        if [ "$replace" = 0 ] && [ "$phase" = switching ] && [ "$(readlink current || true)" != "$old" ]; then
            # Do not leave a dangling current if recovery itself is killed.
            rm -f -- ".next-$id"
            switch_link "$old" current || return 1
        fi
        if [ "$(stat -c '%d:%i' -- "$dest" 2>/dev/null)" = "$candidate" ]; then
            move_release "$dest" "$stage" "$replace" || return 1
        elif [ "$(stat -c '%d:%i' -- "$stage" 2>/dev/null)" != "$candidate" ]; then
            return 1
        fi
        if [ "$phase" = publishing ]; then resume_original || return 1; return 0; fi
    fi
    rm -f -- ".next-$id"
    if [ "$(readlink current || true)" != "$old" ]; then switch_link "$old" current || return 1; fi
    switch_link "$previous" previous || failed=1
    restore_file "$work/old" "$unit" || return 1
    restore_file "$work/previous" "$snapshot" || failed=1
    manage daemon-reload || return 1
    if [ "$wasEnabled" = 1 ]; then
        manage enable "$service.service" && ctl is-enabled --quiet "$service.service" || failed=1
    elif [ -f "$unit" ]; then
        [ "$(ctl show -p UnitFileState --value "$service.service")" = disabled ] || failed=1
    fi
    resume_original || failed=1
    [ "$(readlink current || true)" = "$old" ] && [ "$(readlink previous || true)" = "$previous" ] || failed=1
    [ "$failed" = 0 ]
}
# Discard only superseded packages with the same path, inode and timestamps
# as at extraction. This inventory detects local changes, it is not a backup.
# "unpublished" is only used before switching any links or launching a unit.
cleanup_release() {
    local release=$1
    if [ -n "$stage" ] && [ "$release" = "$stage" ]; then
        [ -d "$stage" ] && [ ! -L "$stage" ] || return 0
    else
        valid_release "$release" || return 0
    fi
    [ "$release" != "$(readlink current || true)" ] && [ "$release" != "$(readlink previous || true)" ] || return 0
    python3 - "$release" "$2" <<'PY'
import json, pathlib, shutil, sys
root = pathlib.Path(sys.argv[1])
if sys.argv[2] != 'unpublished':
    manifest = root / '.snet-files.json'
    if not manifest.is_file() or manifest.is_symlink():
        print('Kept release without inventory:', root)
        sys.exit()
    with manifest.open() as f:
        expected = json.load(f)
    if not isinstance(expected, dict):
        sys.exit('Invalid release inventory')
    for path in root.rglob('*'):
        if path == manifest:
            continue
        if path.is_symlink() or (path.is_dir() and path.is_mount()):
            print('Kept release with link or mount:', root)
            sys.exit()
        stat = path.stat()
        if expected.pop(str(path.relative_to(root)), None) != [stat.st_ino, stat.st_size, stat.st_mtime_ns, stat.st_ctime_ns]:
            print('Kept release with local changes:', root)
            sys.exit()
    if expected:
        print('Kept release with local changes:', root)
        sys.exit()
shutil.rmtree(root)
PY
}
# Only a completed exchange or archive can donate a backup. Index by insertion
# order, never by release mtimes (which are copied from the old installation).
# The directory and service locks remain held until this maintenance finishes.
maintain_backups() {
    local source=$1 limit=$2
    if [ ! -d "$stage" ]; then
        source=""
        [ "$limit" != 0 ] || return 0
    fi
    python3 -I - "$base" "$service" "$scope" "$user" "$id" "$source" "$limit" <<'PY'
import json, os, re, shutil, stat, sys, tempfile

base, service, scope, user, key, source, limit = sys.argv[1:]
limit = int(limit)
index = '.snet-backups.json'
owner = [base, service, scope, user]

def identity(name, device):
    """Only identify real directories on the backup filesystem."""
    try:
        info = os.lstat(name)
    except FileNotFoundError:
        return None
    if not stat.S_ISDIR(info.st_mode) or info.st_dev != device:
        return None
    return [info.st_ino, info.st_ctime_ns]

def load_index():
    if not os.path.lexists(index):
        return {}
    fd = os.open(index, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, 'rb') as stream:
        info = os.fstat(fd)
        if not stat.S_ISREG(info.st_mode) or info.st_size > 16 * 1024 * 1024:
            raise ValueError('Invalid backup index')
        saved = json.load(stream)
    if saved['owner'] != owner or saved['version'] != 1:
        raise ValueError('Backup index owner or format mismatch')
    result = {}
    for name, ino, changed in saved['entries']:
        if not re.fullmatch('[0-9a-f]{32}', name) or name in result or type(ino) != int or type(changed) != int:
            raise ValueError('Invalid backup record')
        result[name] = [ino, changed]
    return result

def save_index(records):
    entries = [[name, *stamp] for name, stamp in records.items()]
    fd, tmp = tempfile.mkstemp(prefix='.snet-index-', dir='.')
    try:
        with os.fdopen(fd, 'w') as stream:
            json.dump(dict(owner=owner, version=1, entries=entries), stream)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(tmp, index)
    finally:
        if os.path.exists(tmp):
            os.unlink(tmp)

def mounted_directories():
    """Also exclude bind mounts, which can have the same device number."""
    protected = set()
    with open('/proc/self/mountinfo', 'rb') as entries:
        for line in entries:
            raw = re.sub(rb'\\([0-7]{3})', lambda m: bytes([int(m[1], 8)]), line.split()[4])
            mount = os.fsdecode(raw)
            if mount == base + '/releases' or mount.startswith(base + '/releases/'):
                raise ValueError('Mounted release tree')
            path = os.path.relpath(mount)
            if path == '.':
                raise ValueError('Mounted backup root')
            protected.add(path.split('/')[0])
    return protected

def maintain():
    if os.getcwd() != base or not shutil.rmtree.avoids_symlink_attacks:
        raise ValueError('Cannot verify deployment root')
    if not stat.S_ISDIR(os.lstat('releases').st_mode):
        raise ValueError('Invalid release root')
    protected = set()
    for link in ('current', 'previous'):
        if link == 'previous' and not os.path.lexists(link):
            continue
        target = os.readlink(link)
        if not re.fullmatch(r'releases/[A-Za-z0-9][A-Za-z0-9_.+-]{0,95}', target):
            raise ValueError('Invalid release link')
        info = os.lstat(target)
        if not stat.S_ISDIR(info.st_mode):
            raise ValueError('Invalid release directory')
        protected.add((info.st_dev, info.st_ino))
    directory = os.open('backups', os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        os.fchdir(directory)
        device = os.fstat(directory).st_dev
    finally:
        os.close(directory)
    records = load_index()
    if source:
        stamp = identity(key, device)
        if not stamp or source != f'{device}:{stamp[0]}' or key in records:
            raise ValueError('Backup directory changed')
        records[key] = stamp
    elif os.path.lexists(key):
        raise ValueError('Unexpected backup folder')
    if not records:
        return
    removed = 0
    skipped = 0
    # Persist the new entry before attempting deletion. A partial pass can
    # leave missing entries, which the next successful pass will reconcile.
    if source:
        save_index(records)
    if limit and len(records) > limit:
        mounted = mounted_directories()
        # Never enumerate unknown directories or use them to satisfy the quota.
        for name, stamp in list(records.items()):
            if name in mounted or (device, stamp[0]) in protected or identity(name, device) != stamp:
                del records[name]
                skipped += 1
        for name in list(records)[:-limit]:
            if identity(name, device) != records[name]:
                raise ValueError('Backup changed during cleanup')
            shutil.rmtree(name)
            del records[name]
            removed += 1
    if removed or skipped:
        save_index(records)
    if limit:
        print(f'备份自动清理 / Backup retention: removed {removed}, kept {len(records)}, limit {limit}')
    if skipped:
        print(f'备份变化或已移除，跳过 / Backup cleanup skipped: {skipped}')

try:
    maintain()
except (OSError, ValueError, KeyError, TypeError, RecursionError) as error:
    sys.exit(str(error))
PY
}
finish() {
    status=$?
    trap - EXIT
    trap '' HUP INT TERM PIPE
    set +e
    if [ "$committing" = 1 ] && [ ! -e "$journal" ] && [ -f "$receipt" ]; then phase=committed; fi
    if [[ "$phase" = copying || "$phase" = publishing || "$phase" = switching ]]; then
        if recover && clear_transaction; then
            echo "已恢复原服务状态 / Previous state restored" >&2
        else
            echo "恢复未完成，已保留现场 / Recovery incomplete, verify service, links and backups: $base $stage $work" >&2
            exit 1
        fi
    fi
    if [ "$phase" != committed ] && [ -n "$stage" ]; then
        if [ "$phase" != switching ]; then phase=unpublished; fi
        cleanup_release "$stage" "$phase" || echo "检查残留目录 / Check failed release: $stage" >&2
        # A fully recovered candidate may contain data written during startup.
        # Register it only. Never prune on a failed or interrupted deployment.
        if [ "$phase" = switching ] && [ -d "$stage" ]; then
            maintain_backups "$candidate" 0 || echo "备份登记失败 / Backup cleanup skipped" >&2
        fi
    fi
    if [ -n "$saved" ]; then discard_saved; fi
    rm -f -- "$work/record" "$work/old" "$work/new" "$work/previous" "$work/history"
    rmdir "$work"
    exit "$status"
}
# Persist only validated identifiers, file digests and the pre-operation state.
# Unit copies live under the manager's own directory, never in a writable release.
install_atomic() {
    local next="$2.$id.next"
    [ ! -L "$next" ] && { [ ! -e "$next" ] || [ -f "$next" ]; } &&
        admin install -m 644 -- "$1" "$next" && sync "$next" &&
        admin mv -Tf -- "$next" "$2"
}
digest() {
    local value
    if [ ! -e "$1" ] && [ ! -L "$1" ]; then echo -; return; fi
    [ -f "$1" ] && [ ! -L "$1" ] && value=$(sha256sum < "$1") || return 1
    echo "${value%% *}"
}
identity() {
    if [ -z "$1" ] || { [ ! -e "$1" ] && [ ! -L "$1" ]; }; then echo -; return; fi
    [ -d "$1" ] && [ ! -L "$1" ] && stat -c '%d:%i' -- "$1"
}
flush_state() {
    # The unit directory and releases may be on different filesystems.
    sync -f "$base" || return 1
    if [ "$(stat -c %d "$base")" != "$(stat -c %d "$unitDir")" ]; then sync -f "$unitDir"; fi
}
write_record() {
    local summary
    {
        printf '%s\n' "Snet.Deploy 1" "$marker" "$scope $service"
        printf '%s\n' "$action|$id|$1|$wasEnabled|$wasActive|$same|$replace"
        printf '%s\n' "$old|$previous|$dest|$entry|$oldEntry|$oldEntryHash"
        printf '%s\n' "$baseIdentity|$oldIdentity|$previousIdentity|$candidate|$archived|$entryHash"
        printf '%s\n' "$oldHash|$previousHash|$newHash|$historyHash"
    } > "$work/record"
    summary=$(digest "$work/record")
    printf '%s\n' "$summary" >> "$work/record"
    install_atomic "$work/record" "$journal"
    sync "$unitDir"
}
begin_transaction() {
    local source="$dest" assembly
    oldEntry=-; oldEntryHash=-
    if [ -f "$work/old" ]; then
        read -r _ assembly _ < <(grep '^ExecStart=' "$work/old")
        oldEntry=${assembly##*/}
        [[ "$oldEntry" =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.-]*\.dll$ && "$assembly" = "$base/current/$oldEntry" ]] ||
            die "原服务入口无法核对 / Cannot identify original entry"
        oldEntryHash=$(digest "$old/$oldEntry")
        [ "$oldEntryHash" != - ] || die "原服务入口缺失 / Missing original entry"
    fi
    baseIdentity=$(identity "$base")
    oldIdentity=$(identity "$old")
    previousIdentity=$(identity "$previous")
    if [ "$action" = deploy ]; then
        source="$stage"
        candidate=$(identity "$stage")
        archived=$(identity "$dest")
    fi
    entryHash=$(digest "$source/$entry")
    [ "$entryHash" != - ] || die "缺少入口文件 / Missing entry"
    oldHash=$(digest "$work/old")
    previousHash=$(digest "$work/previous")
    newHash=$(digest "$work/new")
    historyHash=$(digest "$work/history")
    [ "$(digest "$unit")" = "$oldHash" ] && [ "$(digest "$snapshot")" = "$previousHash" ] ||
        die "服务配置已变化 / Unit changed"
    admin mkdir -m 755 -- "$journal-$id"
    saved="$journal-$id"
    if [ -f "$unit" ]; then admin install -m 644 -- "$unit" "$saved/old"; sync "$saved/old"; fi
    if [ -f "$snapshot" ]; then admin install -m 644 -- "$snapshot" "$saved/previous"; sync "$saved/previous"; fi
    sync "$saved"
    flush_state
    phase=copying
    write_record copying
}
clear_transaction() {
    flush_state && admin rm -f -- "$journal" && sync "$unitDir"
}
discard_saved() {
    admin rm -f -- "$saved/old" "$saved/previous" &&
        admin rmdir -- "$saved" || echo "保留恢复快照 / Recovery copies retained: $saved" >&2
}
read_record() {
    local -a fields
    local sum
    [ "$(stat -c %s -- "$1")" -le 16384 ] || return 1
    mapfile -t fields < "$1" || return 1
    [ "${#fields[@]}" = 8 ] && [ "${fields[0]}" = "Snet.Deploy 1" ] &&
        [ "${fields[1]}" = "$marker" ] && [ "${fields[2]}" = "$scope $service" ] || return 1
    sum=$(head -n 7 "$1" | sha256sum) || return 1
    [ "${sum%% *}" = "${fields[7]}" ] || return 1
    IFS='|' read -r kind recordId phase wasEnabled wasActive same replace <<< "${fields[3]}"
    IFS='|' read -r old previous dest entry oldEntry oldEntryHash <<< "${fields[4]}"
    IFS='|' read -r baseIdentity oldIdentity previousIdentity candidate archived entryHash <<< "${fields[5]}"
    IFS='|' read -r oldHash previousHash newHash historyHash <<< "${fields[6]}"
    local path
    for path in "$old" "$previous" "$dest"; do
        [[ -z "$path" || "$path" =~ ^releases/[A-Za-z0-9][A-Za-z0-9_.+-]{0,95}$ ]] || return 1
    done
    [[ -n "$dest" && "$recordId" =~ ^[0-9a-f]{32}$ && "$entry" =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.-]*\.dll$ &&
        "$oldEntry" =~ ^(-|[a-zA-Z0-9_][a-zA-Z0-9_.-]*\.dll)$ &&
        "$kind" =~ ^(deploy|rollback)$ && "$phase" =~ ^(copying|switching)$ && "$wasEnabled$wasActive$same$replace" =~ ^[01]{4}$ ]]
}
# read_record also sets release paths and phase, so keep its assignments isolated.
# Compare the last committed operation even when stopped or rolled back.
check_head() (
    recordId=-
    if [ -f "$receipt" ]; then
        read_record "$receipt" || die "成功记录无效，请人工核对 / Invalid deployment receipt"
    fi
    if [ "$action" = deploy ] && [[ -v expectedHead ]]; then
        [[ "$expectedHead" = - || "$expectedHead" =~ ^[0-9a-f]{32}$ ]] ||
            die "预期发布编号无效 / Invalid expected deployment head"
        [ "$recordId" = "$expectedHead" ] ||
            die "远端已有其他发布或回滚，请重新检查 / Deployment head changed"
    fi
)
# Check both sides of renameat2. A kill can occur during the forward exchange,
# or after its inverse while an earlier recovery was still in progress.
verify_transaction() {
    local original="$old" prior="$previous" source="$dest" liveHash snapshotHash
    saved="$journal-$recordId"
    [ -d "$saved" ] && [ ! -L "$saved" ] && [ "$(identity "$base")" = "$baseIdentity" ] &&
        [ "$(digest "$saved/old")" = "$oldHash" ] && [ "$(digest "$saved/previous")" = "$previousHash" ] || return 1
    if [ "$oldHash" != - ]; then owned_unit "$saved/old" || return 1; fi
    if [ "$previousHash" != - ]; then owned_unit "$saved/previous" || return 1; fi
    liveHash=$(digest "$unit") && snapshotHash=$(digest "$snapshot") || return 1
    [[ "$currentLink" = "$old" || ( "$phase" = switching && "$currentLink" = "$dest" ) ]] &&
        [[ "$previousLink" = "$previous" || ( "$phase" = switching && "$same" = 0 && "$previousLink" = "$old" ) ]] &&
        [[ "$liveHash" = "$oldHash" || ( "$phase" = switching && "$liveHash" = "$newHash" ) ]] &&
        [[ "$snapshotHash" = "$previousHash" || ( "$phase" = switching && "$historyHash" != - && "$snapshotHash" = "$historyHash" ) ]] || return 1
    stage=""
    if [ "$kind" = deploy ]; then
        stage="backups/$recordId"
        [ -d backups ] && [ ! -L backups ] || return 1
        if [ "$(identity "$stage")" = "$candidate" ]; then
            [ "$(identity "$dest")" = "$archived" ] || return 1
            source="$stage"
        else
            [ "$phase" = switching ] && [ "$(identity "$dest")" = "$candidate" ] &&
                [ "$(identity "$stage")" = "$archived" ] && valid_release "$dest" || return 1
            if [ "$old" = "$dest" ]; then original="$stage"; fi
            if [ "$previous" = "$dest" ]; then prior="$stage"; fi
        fi
    fi
    [ "$(identity "$original")" = "$oldIdentity" ] && [ "$(identity "$prior")" = "$previousIdentity" ] &&
        [ "$(digest "$source/$entry")" = "$entryHash" ] || return 1
    if [ -n "$old" ]; then
        valid_release "$old" "$original" && [ "$(digest "$original/$oldEntry")" = "$oldEntryHash" ] || return 1
    fi
    if [ -n "$previous" ]; then valid_release "$previous" "$prior" || return 1; fi
    if [ "$phase" = copying ] && [ "$state" != absent ]; then
        [[ "$wasEnabled:$startup" = 1:enabled || "$wasEnabled:$startup" = 0:disabled ]] || return 1
    fi
}
inspect_locked() {
    local lock currentLink previousLink state=absent startup=- pid confirmed=- rawHead=- backup=-
    # Never create a lock, owner marker or directory during inspection.
    for lock in "$serviceLock" "$base/.snet-lock"; do
        [ ! -L "$lock" ] && { [ ! -e "$lock" ] || [ -f "$lock" ]; } || die "Invalid lock: $lock"
        if [ -f "$lock" ]; then
            if [ "$lock" = "$serviceLock" ]; then exec 8<"$lock"; flock -n 8 || return 75
            else exec 9<"$lock"; flock -n 9 || return 75; fi
        fi
    done
    check_ownership
    if [ -d "$base" ]; then cd -- "$base"; [ "$base" -ef . ] || die "Destination changed"; fi
    currentLink=$(readlink -- "$base/current" || true)
    previousLink=$(readlink -- "$base/previous" || true)
    if [ -f "$unit" ]; then
        state=$(ctl show -p ActiveState --value "$service.service")
        startup=$(ctl show -p UnitFileState --value "$service.service")
        [[ "$state" =~ ^(active|inactive|failed)$ && "$startup" =~ ^(enabled|disabled)$ ]] ||
            die "服务状态不稳定 / Unstable service state"
    fi
    if [ -f "$journal" ]; then
        [ "$serviceLock" -ef /proc/self/fd/8 ] && [ "$base/.snet-lock" -ef /proc/self/fd/9 ] &&
            [ -f "$base/.snet-service" ] &&
            read_record "$journal" && verify_transaction ||
            die "事务、版本、配置或备份不匹配 / Transaction, release, unit or backup mismatch"
        if [ "$action" = recover ]; then
            [ "${id:-}" = "$recordId" ] || die "待恢复的操作已变化 / Transaction changed"
            work="$saved"
            action="$kind"
            if [ "$phase" = copying ] && [ "$state" = active ] && [ "$wasActive" = 0 ]; then phase=switching; fi
            recover && clear_transaction || die "恢复未完成，已保留现场 / Recovery incomplete: $base $saved"
            discard_saved
            echo "已恢复原服务状态 / Previous state restored: $base"
            if [ -d "$stage" ]; then echo "已保留待核对的数据 / Files retained for review: $base/$stage"; fi
            return
        fi
        echo "SNET_INSPECT pending - $recordId"
        echo "可恢复上次操作 / Interrupted: $kind ($phase), current → ${old:--}, previous → ${previous:--}, active=$wasActive, enabled=$wasEnabled"
        echo "恢复记录 / Recovery record: $journal"
        if [ -d "$stage" ]; then backup="$stage"; fi
    else
        [ "$action" != recover ] || die "没有待恢复的操作 / No pending transaction"
        if [ -f "$receipt" ]; then
            read_record "$receipt" || die "成功记录无效 / Invalid deployment receipt"
            rawHead="$recordId"
            if [ "$kind" = deploy ] && [ "$state" = active ] && [ "$currentLink" = "$dest" ] &&
                [ "$(identity "$base")" = "$baseIdentity" ] && [ "$(identity "$dest")" = "$candidate" ] &&
                [ "$(digest "$unit")" = "$newHash" ] && [ "$(digest "$dest/$entry")" = "$entryHash" ] &&
                pid=$(ctl show -p MainPID --value "$service.service") && [[ "$pid" =~ ^[1-9][0-9]*$ ]] &&
                [ "/proc/$pid/cwd" -ef "$base/current" ] && ctl is-active --quiet "$service.service"; then
                confirmed="$recordId"
            fi
        fi
        echo "SNET_INSPECT clean $confirmed - $rawHead"
        echo "无中断记录 / No pending transaction"
    fi
    echo "current=${currentLink:--} · previous=${previousLink:--} · $service.service=$state ($startup) · backup=$backup"
}

for x in systemctl flock; do command -v "$x" >/dev/null || die "缺少 / Missing $x"; done
if [ "$action" = inspect ]; then
    # Return a stable first line even when an inner ownership check fails.
    set +e
    report=$(set -e; inspect_locked 2>&1)
    result=$?
    set -e
    case "$result" in
        0) printf '%s\n' "$report" ;;
        75) echo "SNET_INSPECT busy - -"; echo "服务或目录正忙 / Service or directory is busy" ;;
        *) echo "SNET_INSPECT manual - -"
           echo "请人工核对版本链接、服务和备份 / Review release links, unit and backups: $base $unit $journal"
           printf '%s\n' "$report" ;;
    esac
    exit 0
fi
if [ "$action" = recover ]; then
    inspect_locked
    exit 0
fi
if [ "$action" = diagnose ]; then
    check_ownership
    ctl show -p ActiveState -p SubState -p MainPID -p NRestarts -p Result "$service.service"
    verify_running
    exit 0
fi
if [ "$action" != manage ]; then
    [ "$(uname -m)" = "$machine" ] || die "CPU 架构不匹配 / Wrong CPU architecture"
    runtime=${runtime:-dotnet}
    for x in "$runtime" python3; do command -v "$x" >/dev/null || die "缺少 / Missing $x"; done
    runtime=$(command -v "$runtime")
    "$runtime" --list-runtimes | grep "^Microsoft.NETCore.App $net\.0\." >/dev/null || die "缺少 / Missing .NET $net Runtime"
    if [ "$scope" = user ]; then
        check_parent "$base"
        check_parent "$unitDir"
    else
        elevate -l systemctl restart "$service.service" >/dev/null ||
            die "请检查 sudo 授权及本次会话密码，或使用用户级服务 / Check sudo rights and session password"
    fi
fi
check_ownership
if [ "$action" = check ]; then
    echo "SNET_PREFLIGHT_OK"
    exit 0
fi
if [ "$action" = rollback ]; then
    [ -L "$base/previous" ] && [ -L "$base/current" ] || die "没有可回滚版本 / No previous release"
fi

# Lock the service as well as the directory. Other deploy clients can use
# a different directory for the same unit, or a different scope for this base.
if [ "$scope" = user ]; then mkdir -p "$unitDir"; fi
if [ ! -f "$serviceLock" ]; then (umask 022; admin touch "$serviceLock"); fi
exec 8<"$serviceLock"
flock -n 8 || die "服务正在操作中 / Service is busy"
check_ownership
if [ ! -d "$base" ]; then
    if [ "$scope" = user ]; then
        mkdir -p -- "$base"
    else
        # A competing deployment must never chown a directory it did not create.
        admin mkdir -p -- "$(dirname -- "$base")"
        admin mkdir -m 755 -- "$base" || die "目标目录已变化 / Destination changed"
        admin chown -- "$user" "$base"
    fi
fi
cd -- "$base"
exec 9>>.snet-lock
flock -n 9 || die "目录正在部署中 / Directory is busy"
[ "$base" -ef . ] || die "目标目录已变化 / Destination changed"
# Recheck expectedHead under both locks before writing any deployment state.
check_ownership
if [ "$action" = manage ]; then
    case "$command" in
        daemon-reload) manage daemon-reload ;;
        start|stop|restart|reload|enable|disable) manage "$command" "$service.service" ;;
        *) die "未知操作 / Unsupported service command" ;;
    esac
    if [ "${verifyChange:-0}" = 1 ]; then
        if [ "$command" = stop ]; then
            [ "$(ctl show -p ActiveState --value "$service.service")" = inactive ] || die "服务未停止 / Service did not stop"
        else
            verify_running
        fi
        ctl show -p ActiveState -p SubState -p MainPID "$service.service"
    fi
    exit 0
fi
[[ "$id" =~ ^[0-9a-f]{32}$ ]] || die "Invalid release ID"
if [ "$action" = deploy ]; then
    backupLimit=${backupLimit-0}
    [[ "$backupLimit" =~ ^(0|[1-9][0-9]?|100)$ ]] || die "备份保留数量无效 / Invalid backup retention"
    [[ -z "${version:-}" || "$version" =~ ^[A-Za-z0-9][A-Za-z0-9_.+-]{0,95}$ ]] || die "Invalid release version"
    [ ! -L backups ] && { [ ! -e backups ] || [ -d backups ]; } || die "Invalid backup directory"
    (set -C; printf '%s\n%s %s\n' "$service" "$scope" "$user" > ".owner-$id")
    mv -Tf ".owner-$id" .snet-service
    mkdir -p releases
    mkdir -p -m 700 backups
fi
same=0
old=$(readlink current || true)
previous=$(readlink previous || true)
work=$(mktemp -d)
archived=""
wasEnabled=0; wasActive=0; phase=prepare; stage=""; candidate=""; replace=0; committing=0; saved=""

trap finish EXIT
trap 'exit 130' HUP INT TERM
[ ! -f "$unit" ] || cp -- "$unit" "$work/old"
[ ! -f "$snapshot" ] || cp -- "$snapshot" "$work/previous"
if [ "$action" = deploy ]; then
    dest=releases/${version:-$id}
    if [ -e "$dest" ] || [ -L "$dest" ]; then
        { [ "$dest" = "$old" ] || [ "$dest" = "$previous" ]; } &&
            [ -n "${version:-}" ] && valid_release "$dest" && [ -f "$dest/.snet-version" ] &&
            [ "$(head -c 256 "$dest/.snet-version")" = "$version" ] ||
            die "同名目录不属于当前或上一版本 / Release directory conflict: $dest"
        replace=1
    fi
    [ "$(stat -c %d releases)" = "$(stat -c %d backups)" ] || die "版本与备份目录必须在同一文件系统 / Different release filesystems"
    mkdir "backups/$id"
    stage=backups/$id
    phase=unpublished
    if [ -n "${version:-}" ] && [ -n "$old" ] && [ -f "$old/.snet-version" ] && [ "$(head -c 256 "$old/.snet-version")" = "$version" ]; then same=1; fi
    python3 - "$archive" "$stage" "$entry" "$runtime" <<'PY'
import sys,zipfile,os,shutil,json,subprocess,stat
file,dest,entry,runtime=sys.argv[1:]
with zipfile.ZipFile(file) as z:
    size = 0
    names = set()
    for item in z.infolist():
        name = item.filename[:-1] if item.is_dir() else item.filename
        parts = name.split('/')
        if parts[0] in ('.snet-version', '.snet-files.json'):
            sys.exit('Reserved deployment file in ZIP: ' + name)
        if (name in names or any(part in ('', '.', '..') for part in parts) or '\\' in name
                or item.orig_filename != item.filename or stat.S_ISLNK(item.external_attr >> 16)):
            sys.exit('Invalid ZIP path: ' + name)
        names.add(name)
        size += item.file_size
        if item.file_size > 4 << 30 or size > 8 << 30: sys.exit('ZIP size limit exceeded')
    if entry not in names or os.path.basename(entry) != entry: sys.exit('Missing entry in ZIP')
    if shutil.disk_usage(dest).free < size + 67108864: sys.exit("磁盘空间不足")
    z.extractall(dest)
rc=json.load(open(os.path.join(dest,entry[:-4]+".runtimeconfig.json")))['runtimeOptions']
if 'Microsoft.AspNetCore.App' in str(rc) and 'Microsoft.AspNetCore.App '+rc['tfm'][3:]+'.' not in subprocess.check_output([runtime,'--list-runtimes'],text=True): sys.exit("缺少 ASP.NET Core Runtime")
PY
    settings=$(while IFS= read -r line; do
        if [ -n "$line" ]; then printf 'Environment="%s"\n' "$line"; fi
    done <<< "${environment:-}")
    if [ -n "${listen:-}" ]; then settings+=$'\n'"Environment=\"ASPNETCORE_URLS=$listen\""; fi
    cat > "$work/new" <<EOF
$marker
# Snet.Health $health
[Unit]
Description=${description:-$service}
After=network-online.target
Wants=network-online.target
[Service]
Type=simple
$user_line
WorkingDirectory=$base/current
$settings
ExecStart=$runtime $base/current/$entry${args:+ $args}
Restart=${restart:-on-failure}
RestartSec=${restartSec:-5}
[Install]
WantedBy=$target
EOF
    # Do not copy a live database or miss a final write in the stop handler.
    stop_original
    python3 - "$old" "$stage" "${version:-}" "${preserve:-1}" <<'PY'
import errno, fcntl, json, os, pathlib, re, shutil, stat, sys
old, stage, version, preserve = sys.argv[1:]
root = pathlib.Path(stage)
reserved = {'.snet-version', '.snet-files.json'}
files = []
directories = []
mounts = set()
with open('/proc/self/mountinfo', 'rb') as mountinfo:
    for line in mountinfo:
        raw = re.sub(rb'\\([0-7]{3})', lambda match: bytes([int(match[1], 8)]), line.split()[4])
        mounts.add(os.path.relpath(os.fsdecode(raw)))

def copy_file(src, dst, before):
    """Prefer a copy-on-write clone, never a hard link to a running or rollback release."""
    global clone_supported
    cloned = False
    if clone_supported and before.st_size >= 1048576:
        with open(src, 'rb', opener=lambda path, flags: os.open(path, flags | os.O_NOFOLLOW)) as source, \
             open(dst, 'wb', opener=lambda path, flags: os.open(path, flags | os.O_NOFOLLOW)) as target:
            try:
                fcntl.ioctl(target, 0x40049409, source.fileno())  # Linux FICLONE
                cloned = True
            except OSError as error:
                if error.errno not in (errno.EOPNOTSUPP, errno.ENOTTY, errno.EXDEV, errno.EINVAL, errno.ENOSYS):
                    raise
                clone_supported = False
    if cloned:
        shutil.copystat(src, dst, follow_symlinks=False)
    else:
        shutil.copy2(src, dst, follow_symlinks=False)
    after = src.lstat()
    result = dst.lstat()
    if (not os.path.samestat(before, after) or before.st_ctime_ns != after.st_ctime_ns or
            not stat.S_ISREG(result.st_mode) or result.st_size != before.st_size):
        sys.exit('复制期间文件发生变化 / File changed during copy: ' + str(src))

def scan(source, target, top=False):
    """The freshly extracted tree is the package list, including implicit directories."""
    with os.scandir(source) as entries:
        for item in entries:
            src, dst = pathlib.Path(item.path), target / item.name
            info = item.stat(follow_symlinks=False)
            folder = stat.S_ISDIR(info.st_mode)
            if (not folder and not stat.S_ISREG(info.st_mode)) or str(src) in mounts:
                sys.exit('不支持的链接、挂载或特殊文件 / Unsupported release entry: ' + str(src))
            if top and item.name in reserved:
                if folder: sys.exit('File type conflict: ' + str(src))
                continue
            exists = dst.exists()
            if exists and folder != dst.is_dir():
                sys.exit('文件与目录类型冲突 / File type conflict: ' + str(src))
            if folder:
                if not exists: dst.mkdir()
                scan(src, dst)
                directories.append((src, dst, info))
            elif not exists or (top and preserve == '1' and item.name == 'appsettings.Production.json'):
                files.append((src, dst, info))

if old:
    if old in mounts: sys.exit('Unsupported release entry: ' + old)
    scan(pathlib.Path(old), root, True)
required = sum(info.st_size for _, _, info in files)
if shutil.disk_usage(root).free < required + 67108864:
    sys.exit('保留现场数据的磁盘空间不足 / Insufficient disk space for retained files')
clone_supported = True
for src, dst, before in files:
    copy_file(src, dst, before)
for src, dst, before in directories:
    if src.lstat().st_ctime_ns != before.st_ctime_ns:
        sys.exit('复制期间目录发生变化 / Directory changed during copy: ' + str(src))
    shutil.copystat(src, dst, follow_symlinks=False)
if old:
    print(f'已继承现场文件 / Retained files: {len(files)}, {required} bytes')
(root / '.snet-version').write_text(version + '\n')
del files, directories
with (root / '.snet-files.json').open('x') as f:
    f.write('{')
    separator = ''
    for path in root.rglob('*'):
        if path == root / '.snet-files.json': continue
        info = path.lstat()
        key = json.dumps(str(path.relative_to(root)))
        f.write(f'{separator}{key}:[{info.st_ino},{info.st_size},{info.st_mtime_ns},{info.st_ctime_ns}]')
        separator = ','
    f.write('}')
PY
    phase=publishing
    sync -f "$base"
    write_record switching
    move_release "$stage" "$dest" "$replace"
else
    dest=$previous
    [ "$dest" != "$old" ] && valid_release "$dest" || die "没有可回滚的兼容版本 / No compatible release"
    if [ "${restoreConfiguration:-0}" = 1 ]; then
        # Trust only the service manager's own snapshot, never a unit in the ZIP or release directory.
        owned_unit "$snapshot" && grep -Fxq "# Snet.Release $dest" "$snapshot" ||
            die "上一版无对应服务快照，请仅回滚程序 / No matching unit snapshot, restore the program only"
        enable=$(sed -n 's/^# Snet.Enable //p' "$snapshot")
        [[ "$enable" = enable || "$enable" = disable ]] || die "Invalid snapshot startup state"
        sed '/^# Snet\.Release /d; /^# Snet\.Enable /d' "$snapshot" > "$work/new"
    else
        cp -- "$work/old" "$work/new"
    fi
    configuredHealth=$health
    health=$(sed -n 's/^# Snet\.Health //p' "$work/new")
    if ! grep -q '^# Snet\.Health ' "$work/new"; then health=${configuredHealth:-}; fi
    read -r executable assembly _ < <(grep '^ExecStart=' "$work/new")
    [[ "$executable" = ExecStart=*/dotnet && "$assembly" = "$base/current/"* ]] ||
        die "无效回滚入口 / Invalid rollback entry"
    rollbackEntry=${assembly##*/}
    [[ "$rollbackEntry" =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.-]*\.dll$ ]] &&
        [ "$assembly" = "$base/current/$rollbackEntry" ] && [ -f "$dest/$rollbackEntry" ] ||
        die "上一版不包含服务入口 / Missing previous entry"
    entry=$rollbackEntry
    stop_original
    write_record switching
fi
phase=switching
switch_link "$dest" current
install_atomic "$work/new" "$unit"
manage daemon-reload
if [ "$action" = deploy ] || [ "${restoreConfiguration:-0}" = 1 ]; then manage "$enable" "$service.service"; fi
manage restart "$service.service"
verify_running
if [ "$same" != 1 ] && [ -n "$old" ]; then
    if [ -f "$work/history" ]; then install_atomic "$work/history" "$snapshot"; fi
    switch_link "$old" previous
fi
# The atomic rename is the commit point, even if SSH drops before the reply.
flush_state
committing=1
admin mv -Tf -- "$journal" "$receipt"
phase=committed
sync "$unitDir"
if [ "$same" = 1 ]; then
    echo "同版本已覆盖 / Replaced version $version"
fi
if [ "$action" = deploy ]; then
    # An exchanged directory is already in backups. Never clean the new
    # contents of a reused current/previous path or an unrelated directory.
    retired=$previous
    if [ "$same" = 1 ]; then retired=$old; fi
    if [ "$replace" = 1 ]; then retired=$stage; fi
    if [ -n "$retired" ] && [ "$retired" != "$dest" ]; then
        cleanup_release "$retired" retired || echo "旧包清理失败 / Retired release cleanup failed"
        if [ -d "$retired" ] && [[ "$retired" != "$stage" && ! "$retired" =~ ^releases/[0-9a-f]{32}$ ]] &&
            [ "$retired" != "$(readlink previous || true)" ]; then
            if ! archived=$(stat -c '%d:%i' -- "$retired") || ! move_release "$retired" "$stage" 0; then
                archived=""
                echo "旧版归档失败 / Could not archive: $retired"
            fi
        fi
        if [ -d "$stage" ]; then echo "保留旧版现场副本 / Backup retained: $stage"; fi
    fi
    # The unit and both rollback links are committed. Cleanup is best effort.
    maintain_backups "$archived" "$backupLimit" || echo "备份清理已跳过，请检查备份目录 / Backup cleanup skipped"
fi
if [ "$action" = deploy ] && [ -n "${listen:-}" ]; then echo "ASPNETCORE_URLS=$listen"; fi
echo "systemd 进程运行中 / Service process is running: $dest"
if [ -z "$health" ]; then
    echo "未配置 HTTP 健康检查，未验证网页访问 / No HTTP health check configured. Web access was not tested."
fi
