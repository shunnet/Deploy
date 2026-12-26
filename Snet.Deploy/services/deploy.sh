set -euo pipefail
export LC_ALL=C
export PATH="$PATH:/usr/share/dotnet:/usr/local/share/dotnet:$HOME/.dotnet"
die() { echo "$*" >&2; exit 1; }
[ "$(id -un)" = "$user" ] || die "用户不匹配"
[ "$(uname -m)" = "$machine" ] || die "CPU 架构不匹配"
runtime=${runtime:-dotnet}
for x in "$runtime" python3 systemctl flock; do command -v "$x" >/dev/null || die "缺少 $x"; done

runtime=$(command -v "$runtime")
"$runtime" --list-runtimes | grep "^Microsoft.NETCore.App $net\." >/dev/null || die "缺少 .NET $net Runtime"
[ "$(realpath -m "$base")" = "$base" ] || die "目录不能经过软链接"
scope=${scope:-system}
unit=/etc/systemd/system/$service.service
user_line=User=$user
target=multi-user.target
if [ "$scope" = user ]; then
    unit="$HOME/.config/systemd/user/$service.service"
    user_line=""
    target=default.target
    systemctl --user show-environment >/dev/null || die "用户级 systemd 不可用"
fi
ctl() { if [ "$scope" = user ]; then systemctl --user "$@"; else systemctl "$@"; fi; }
declare -F elevate >/dev/null || elevate() { sudo -n "$@"; }
manage() { if [ "$scope" = user ]; then ctl "$@"; else elevate systemctl "$@"; fi; }
admin() { if [ "$scope" = user ]; then "$@"; else elevate "$@"; fi; }
[ ! -L "$unit" ] || die "服务文件为链接"
marker="# Snet.Deploy $base $user"
if [ -f "$unit" ]; then
    [ "$(head -1 "$unit")" = "$marker" ] || die "已有非本项目服务，请先核对"
elif ctl cat "$service.service" >/dev/null 2>&1; then
    die "存在同名服务"
fi
if [ -d "$base" ]; then
    [ ! -L "$base/.snet-service" ] && [ ! -L "$base/.snet-lock" ] || die "控制文件不能为链接"
    [ -w "$base" ] || die "目标目录不可写"
    [ ! -e "$base/current" ] || [ -L "$base/current" ] || die "current 不是版本链接"
    [ ! -L "$base/releases" ] || die "版本目录不能为链接"
    if [ -e "$base/.snet-service" ]; then
        [ "$(cat "$base/.snet-service")" = "$service" ] || die "目录已分配给其他服务"
    elif [ -n "$(ls -A "$base")" ]; then die "请指定空目录，已有文件不会被覆盖"; fi
fi
if [ "$scope" = system ]; then elevate -l systemctl restart "$service.service" >/dev/null || die "请检查 sudo 授权及本次会话密码，或使用用户级服务 / Check sudo rights and session password"; fi
echo "架构、运行时、服务名和目录检查通过"
[ "$action" != check ] || exit 0
if [ "$scope" = user ]; then
    mkdir -p "$HOME/.config/systemd/user" "$base"
else
    [ -d "$base" ] || admin install -d -m 755 -o "$user" "$base"
fi
cd "$base"
exec 9>.snet-lock
flock -n 9 || die "另一个部署正在进行"
if [ -f .snet-service ]; then [ "$(cat .snet-service)" = "$service" ] || die "服务目录冲突"; fi
echo "$service" > .snet-service
mkdir -p releases
same=0
old=$(readlink current || true)
if [ -n "$old" ]; then [[ "$old" =~ ^releases/[0-9a-f]{32}$ ]] || die "当前版本无效"; fi
work=$(mktemp -d)
wasEnabled=0; wasActive=0; changed=0
ctl is-enabled --quiet "$service.service" && wasEnabled=1
ctl is-active --quiet "$service.service" && wasActive=1
[ ! -f "$unit" ] || cp "$unit" "$work/old"
finish(){
    status=$?
    trap - EXIT HUP INT TERM
    set +e
    if [ "$status" != 0 ] && [ "$changed" = 1 ]; then
        echo "启动未通过，尝试恢复上一个版本" >&2
        manage disable --now "$service.service"
        if [ -n "$old" ]; then ln -sfn "$old" current; else rm -f current; fi
        if [ -f "$work/old" ]; then admin install -m644 "$work/old" "$unit"; else admin rm -f "$unit"; fi
        manage daemon-reload
        if [ "$wasEnabled" = 1 ]; then manage enable "$service.service"; fi
        if [ "$wasActive" = 1 ]; then manage start "$service.service"; fi
    fi
    rm -f "$work/old" "$work/new"
    rmdir "$work"
    exit "$status"
}
trap finish EXIT
trap 'exit 130' HUP INT TERM
if [ "$action" = deploy ]; then
    dest=releases/$id
    mkdir "$dest"
    if [ -n "${version:-}" ] && [ -n "$old" ] && [ -f "$old/.snet-version" ] && [ "$(cat "$old/.snet-version")" = "$version" ]; then same=1; fi
    python3 - "$archive" "$dest" "$entry" "$runtime" <<'PY'
import sys,zipfile,os,shutil,json,subprocess
file,dest,entry,runtime=sys.argv[1:]
with zipfile.ZipFile(file) as z:
    if shutil.disk_usage(dest).free < sum(i.file_size for i in z.infolist())+67108864: sys.exit("磁盘空间不足")
    z.extractall(dest)
rc=json.load(open(os.path.join(dest,entry[:-4]+".runtimeconfig.json")))['runtimeOptions']
if 'Microsoft.AspNetCore.App' in str(rc) and 'Microsoft.AspNetCore.App '+rc['tfm'][3:]+'.' not in subprocess.check_output([runtime,'--list-runtimes'],text=True): sys.exit("缺少 ASP.NET Core Runtime")
PY
    if [ "${preserve:-1}" = 1 ] && [ -f current/appsettings.Production.json ]; then cp current/appsettings.Production.json "$dest/"; fi
    printf '%s\n' "${version:-}" > "$dest/.snet-version"
    settings=$(while IFS= read -r line; do
        if [ -n "$line" ]; then printf 'Environment="%s"\n' "$line"; fi
    done <<< "${environment:-}")
    if [ -n "${listen:-}" ]; then settings+=$'\n'"Environment=\"ASPNETCORE_URLS=$listen\""; fi
    cat > "$work/new" <<EOF
$marker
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
    dest=$(readlink previous)
    [[ "$dest" =~ ^releases/[0-9a-f]{32}$ ]] && [ -f "$dest/$entry" ] && [ -f "$work/old" ] || die "没有可回滚的兼容版本"
    grep -Fqx "ExecStart=$runtime $base/current/$entry${args:+ $args}" "$work/old" || die "入口已变化，无法安全回滚"
    cp "$work/old" "$work/new"
fi
changed=1
ln -s "$dest" ".next-$id"
mv -Tf ".next-$id" current
admin install -m644 "$work/new" "$unit"
manage daemon-reload
if [ "$action" = deploy ]; then manage "$enable" "$service.service"; fi
manage restart "$service.service"
sleep 3
ctl is-active --quiet "$service.service" || die "服务未正常启动"
if [ -n "$health" ]; then
    python3 - "$health" <<'PY'
import http.client,sys,time,urllib.parse
u=urllib.parse.urlsplit(sys.argv[1])
for i in range(5):
    conn=(http.client.HTTPSConnection if u.scheme=="https" else http.client.HTTPConnection)(u.hostname,u.port,timeout=5)
    try:
        conn.request('GET',u.path or '/')
        status=conn.getresponse().status
        if 200 <= status < 400: break
    except (OSError,http.client.HTTPException): pass
    finally: conn.close()
    time.sleep(1)
else: sys.exit('HTTP health check failed')
PY
fi
if [ "$same" = 1 ]; then
    echo "同版本已覆盖 / Replaced version $version"
    if [ "$(readlink previous || true)" != "$old" ] && [ ! -L "$old" ]; then
        rm -rf -- "$old" || echo "旧包清理失败" >&2
    fi
elif [ -n "$old" ]; then ln -sfn "$old" previous; fi
if [ -n "${listen:-}" ]; then echo "ASPNETCORE_URLS=$listen"; fi
echo "服务运行正常 $dest"
