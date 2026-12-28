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
ctl() { if [ "$scope" = user ]; then systemctl --user "$@"; else systemctl "$@"; fi; }
declare -F elevate >/dev/null || elevate() { sudo -n "$@"; }
manage() { if [ "$scope" = user ]; then ctl "$@"; else elevate systemctl "$@"; fi; }
admin() { if [ "$scope" = user ]; then "$@"; else elevate "$@"; fi; }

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
    [[ "$1" =~ ^releases/[0-9a-f]{32}$ ]] && [ -d "$base/$1" ] && [ ! -L "$base/$1" ]
}
check_ownership() {
    local owner active path
    [ "$(realpath -m "$base")" = "$base" ] || die "目录已改变 / Destination changed"
    for path in "$unit" "$snapshot" "$serviceLock" "$base/.snet-service" "$base/.snet-lock"; do
        [ ! -L "$path" ] && { [ ! -e "$path" ] || [ -f "$path" ]; } ||
            die "控制文件必须是普通文件 / Invalid control file: $path"
    done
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
    elif [ "$action" = manage ] || [ "$action" = rollback ]; then
        die "尚无本工具部署的服务 / No managed unit"
    else
        [ "$(ctl show -p LoadState --value "$service.service")" = not-found ] ||
            die "存在同名服务或无法检查 / Unit exists or cannot be checked"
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
}

for x in systemctl flock; do command -v "$x" >/dev/null || die "缺少 / Missing $x"; done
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
    echo "架构、运行时、服务名和目录检查通过 / Architecture, runtime, unit and directory checked"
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
check_ownership
if [ "$action" = manage ]; then
    case "$command" in
        daemon-reload) manage daemon-reload ;;
        start|stop|restart|reload|enable|disable) manage "$command" "$service.service" ;;
        *) die "未知操作 / Unsupported service command" ;;
    esac
    exit 0
fi
[[ "$id" =~ ^[0-9a-f]{32}$ ]] || die "Invalid release ID"
if [ "$action" = deploy ]; then
    (set -C; printf '%s\n%s %s\n' "$service" "$scope" "$user" > ".owner-$id")
    mv -Tf ".owner-$id" .snet-service
    mkdir -p releases
fi
same=0
old=$(readlink current || true)
previous=$(readlink previous || true)
work=$(mktemp -d)
wasEnabled=0; wasActive=0; phase=prepare; created=""
ctl is-enabled --quiet "$service.service" && wasEnabled=1
ctl is-active --quiet "$service.service" && wasActive=1

# Replace symlinks atomically; never follow a directory-valued link.
switch_link() {
    if [ -n "$1" ]; then
        ln -s -- "$1" ".next-$id" && mv -Tf ".next-$id" "$2"
    else
        rm -f -- "$2"
    fi
}
restore_file() {
    if [ -f "$1" ]; then admin install -m 644 "$1" "$2"; else admin rm -f -- "$2"; fi
}
recover() {
    local failed=0
    echo "验证未完成，尝试恢复 / Attempting recovery" >&2
    if [ -f "$unit" ]; then manage disable --now "$service.service" || failed=1; fi
    rm -f -- ".next-$id"
    switch_link "$old" current || failed=1
    switch_link "$previous" previous || failed=1
    restore_file "$work/old" "$unit" || failed=1
    restore_file "$work/previous" "$snapshot" || failed=1
    manage daemon-reload || failed=1
    if [ "$wasEnabled" = 1 ]; then
        manage enable "$service.service" && ctl is-enabled --quiet "$service.service" || failed=1
    fi
    if [ "$wasActive" = 1 ]; then
        manage start "$service.service" && ctl is-active --quiet "$service.service" || failed=1
    fi
    [ "$(readlink current || true)" = "$old" ] && [ "$(readlink previous || true)" = "$previous" ] || failed=1
    [ "$failed" = 0 ]
}
# Discard only superseded packages with the same path, inode and timestamps
# as at extraction. This inventory detects local changes, it is not a backup.
# "unpublished" is only used before switching any links or launching a unit.
cleanup_release() {
    local release=$1
    valid_release "$release" || return 0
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
    actual = {}
    for path in root.rglob('*'):
        if path == manifest:
            continue
        if path.is_symlink() or (path.is_dir() and path.is_mount()):
            print('Kept release with link or mount:', root)
            sys.exit()
        stat = path.stat()
        actual[str(path.relative_to(root))] = [stat.st_ino, stat.st_size, stat.st_mtime_ns, stat.st_ctime_ns]
    if expected != actual:
        print('Kept release with local changes:', root)
        sys.exit()
shutil.rmtree(root)
PY
}
finish() {
    status=$?
    trap - EXIT
    trap '' HUP INT TERM
    set +e
    if [ "$phase" = switching ]; then
        if recover; then
            echo "已恢复原服务状态 / Previous state restored" >&2
        else
            echo "恢复未完成，请手动核实 / Recovery incomplete, verify service and links: $base" >&2
            created=""
        fi
    fi
    if [ "$phase" != committed ] && [ -n "$created" ]; then
        cleanup_release "$created" "$phase" || echo "检查残留目录 / Check failed release: $created" >&2
    fi
    rm -f -- "$work/old" "$work/new" "$work/previous" "$work/history"
    rmdir "$work"
    exit "$status"
}
trap finish EXIT
trap 'exit 130' HUP INT TERM
[ ! -f "$unit" ] || cp -- "$unit" "$work/old"
[ ! -f "$snapshot" ] || cp -- "$snapshot" "$work/previous"
if [ "$action" = deploy ]; then
    dest=releases/$id
    mkdir "$dest"
    created=$dest
    phase=unpublished
    if [ -n "${version:-}" ] && [ -n "$old" ] && [ -f "$old/.snet-version" ] && [ "$(cat "$old/.snet-version")" = "$version" ]; then same=1; fi
    python3 - "$archive" "$dest" "$entry" "$runtime" "${version:-}" "${preserve:-1}" <<'PY'
import sys,zipfile,os,shutil,json,subprocess,pathlib
file,dest,entry,runtime,version,preserve=sys.argv[1:]
root=pathlib.Path(dest)
with zipfile.ZipFile(file) as z:
    if shutil.disk_usage(dest).free < sum(i.file_size for i in z.infolist())+67108864: sys.exit("磁盘空间不足")
    z.extractall(dest)
rc=json.load(open(os.path.join(dest,entry[:-4]+".runtimeconfig.json")))['runtimeOptions']
if 'Microsoft.AspNetCore.App' in str(rc) and 'Microsoft.AspNetCore.App '+rc['tfm'][3:]+'.' not in subprocess.check_output([runtime,'--list-runtimes'],text=True): sys.exit("缺少 ASP.NET Core Runtime")
production = pathlib.Path('current/appsettings.Production.json')
if preserve == '1' and production.is_file() and not production.is_symlink():
    shutil.copy(production, root)
(root / '.snet-version').write_text(version + '\n')
inventory = {}
for path in root.rglob('*'):
    if path.name == '.snet-files.json': sys.exit('Reserved deployment file in ZIP')
    stat = path.stat()
    inventory[str(path.relative_to(root))] = [stat.st_ino, stat.st_size, stat.st_mtime_ns, stat.st_ctime_ns]
with (root / '.snet-files.json').open('x') as f:
    json.dump(inventory, f)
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
fi
phase=switching
switch_link "$dest" current
admin install -m644 "$work/new" "$unit"
manage daemon-reload
if [ "$action" = deploy ] || [ "${restoreConfiguration:-0}" = 1 ]; then manage "$enable" "$service.service"; fi
manage restart "$service.service"
# A 200 response from a stale listener or a crash loop must not be considered success.
pid=$(ctl show -p MainPID --value "$service.service")
[[ "$pid" =~ ^[1-9][0-9]*$ ]] || die "无法读取服务进程 / Missing service PID"
check_running() {
    ctl is-active --quiet "$service.service" &&
        [ "$(ctl show -p MainPID --value "$service.service")" = "$pid" ] &&
        [ "$(ctl show -p NRestarts --value "$service.service")" = 0 ] ||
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
if [ "$same" != 1 ] && [ -n "$old" ]; then
    if [ -f "$work/old" ]; then
        startup=disable
        if [ "$wasEnabled" = 1 ]; then startup=enable; fi
        sed '/^# Snet\.Release /d; /^# Snet\.Enable /d' "$work/old" > "$work/history"
        printf '# Snet.Release %s\n# Snet.Enable %s\n' "$old" "$startup" >> "$work/history"
        admin install -m644 "$work/history" "$snapshot"
    fi
    switch_link "$old" previous
fi
# No exit trap may point current at a retired directory once cleanup begins.
phase=committed
if [ "$same" = 1 ]; then
    echo "同版本已覆盖 / Replaced version $version"
    cleanup_release "$old" retired || echo "旧包清理失败 / Retired release cleanup failed"
elif [ "$action" = deploy ] && [ -n "$previous" ]; then
    cleanup_release "$previous" retired || echo "旧包清理失败 / Retired release cleanup failed"
fi
if [ "$action" = deploy ] && [ -n "${listen:-}" ]; then echo "ASPNETCORE_URLS=$listen"; fi
echo "systemd 进程运行中 / Service process is running: $dest"
if [ -z "$health" ]; then
    echo "未配置 HTTP 健康检查，未验证网页访问 / No HTTP health check configured. Web access was not tested."
fi
