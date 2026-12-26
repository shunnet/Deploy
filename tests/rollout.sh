#!/usr/bin/env bash
# Isolated release switching with stubbed systemd, sudo and dotnet.
set -euo pipefail
root=$(mktemp -d)
trap 'rm -rf -- "$root"' EXIT
mkdir "$root/bin" "$root/units" "$root/app"
export PATH="$root/bin:$PATH"
cat > "$root/bin/dotnet" <<'EOF'
#!/bin/sh
echo "Microsoft.NETCore.App 11.0.1"
EOF
cat > "$root/bin/sudo" <<'EOF'
#!/bin/sh
if [ "$1" = -k ]; then
    [ "$2" = -S ] && [ "$3" = -p ] && [ "$4" = "" ] || exit 1
    shift 4
    IFS= read -r password && [ "$password" = 'fixture-only' ] || exit 1
elif [ "$1" = -n ]; then
    shift
    [ "${requireAuth:-}" != yes ] || exit 1
else exit 1; fi
[ "$1" = -l ] && exit 0
exec "$@"
EOF
cat > "$root/bin/systemctl" <<'EOF'
#!/bin/sh
echo "$*" >> "$trace"
case "$1" in
  cat) exit 1;;
  is-active) test ! -e current/fail;;
esac
EOF
chmod +x "$root/bin/"*
export trace="$root/calls"
export user="$(id -un)" base="$root/app" machine="$(uname -m)" service=sample net=11 health='' enable=enable entry=Demo.dll archive="$root/app.zip"
sed -e "s@^unit=/etc/systemd/system/@unit=$root/units/@" -e 's/^sleep 3$/true/' Snet.Deploy/services/deploy.sh > "$root/run.sh"
grep -Fq "unit=$root/units/" "$root/run.sh"
! grep -q '/etc/systemd' "$root/run.sh"
package() {
  python3 - "$archive" "$1" <<'PY'
import zipfile, sys
with zipfile.ZipFile(sys.argv[1],'w') as z:
    z.writestr('Demo.dll',sys.argv[2])
    z.writestr('Demo.runtimeconfig.json','{"runtimeOptions":{"tfm":"net11.0"}}')
    if sys.argv[2]=='bad': z.writestr('fail','yes')
PY
}
run() {
  action="$1" id="$(printf '%032d' "$2")" bash "$root/run.sh"
}
# Restrict probing and package operations to fixtures.
sed 's@^for runtime in .*@for runtime in "$root/bin/dotnet"; do@' Snet.Deploy/services/runtime.sh > "$root/probe.sh"
export root
test "$(net=30 bash "$root/probe.sh")" = "x64 - core ok ok" || test "$(net=30 bash "$root/probe.sh")" = "arm64 - core ok ok"
bash "$root/probe.sh" | grep -Fq "$root/bin/dotnet core ok ok"
echo 'echo "Microsoft.AspNetCore.App 11.0.1"' >> "$root/bin/dotnet"
bash "$root/probe.sh" | grep -Fq "$root/bin/dotnet web ok ok"
(
    elevate(){ echo "$*" >> "$root/apt-trace"; }
    curl(){ : > dotnet-install.sh; }
    apt-cache(){ test "$1" = show; }
    requested='dotnet-sdk-11.0 python3 util-linux'
    source Snet.Deploy/services/install.sh
)
grep -Fxq 'env DEBIAN_FRONTEND=noninteractive apt-get -y --no-remove install python3 util-linux' "$root/apt-trace"
grep -Fxq './dotnet-install.sh --version latest --install-dir /usr/share/dotnet --channel 11.0' "$root/apt-trace"
echo "OK isolated runtime detection and simulated APT"
run check 0
cat Snet.Deploy/services/elevate.sh "$root/run.sh" > "$root/auth.sh"
export requireAuth=yes
for credential in '' wrong; do
  if action=check bash "$root/auth.sh" <<< "$credential"; then exit 1; fi
done
action=check bash "$root/auth.sh" <<< fixture-only
echo "OK sudo missing / incorrect / correct credential"
unset requireAuth
test ! -e "$base/current"
package first
test "$(bash Snet.Deploy/services/versions.sh)" = $'-\n-\n-\n-'
run deploy 1
test "$(bash Snet.Deploy/services/versions.sh)" = "$(readlink "$base/current")"$'\n-\n-\n-'
echo keep > "$base/current/appsettings.Production.json"
package second
export description="Snet Visual Monitoring Platform" restartSec=9 version="1.2.0" args="--environment Production" listen="http://127.0.0.1:7000" environment=$'NO_PROXY=localhost,127.0.0.1\nHF_HUB_OFFLINE=0' restart=always
run deploy 2
grep -Fxq 'Environment="ASPNETCORE_URLS=http://127.0.0.1:7000"' "$root/units/sample.service"
grep -Fxq 'Environment="HF_HUB_OFFLINE=0"' "$root/units/sample.service"
grep -Fxq "ExecStart=$root/bin/dotnet $base/current/Demo.dll --environment Production" "$root/units/sample.service"
grep -Fxq 'Description=Snet Visual Monitoring Platform' "$root/units/sample.service"
grep -Fxq 'Type=simple' "$root/units/sample.service"
grep -Fxq 'RestartSec=9' "$root/units/sample.service"
grep -Fxq 'Restart=always' "$root/units/sample.service"
test "$(cat "$base/current/Demo.dll")" = second
test "$(cat "$base/current/appsettings.Production.json")" = keep
package replaced
export preserve=0 restart=no
run deploy 5
test "$(bash Snet.Deploy/services/versions.sh)" = "$(readlink "$base/current")"$'\n1.2.0\n'"$(readlink "$base/previous")"$'\n-'
test ! -f "$base/current/appsettings.Production.json"
grep -Fxq 'Restart=no' "$root/units/sample.service"
test "$(cat "$base/current/Demo.dll")" = replaced
test "$(cat "$base/previous/Demo.dll")" = first
test "$(ls "$base/releases" | wc -l)" -eq 2
package bad
if run deploy 6; then exit 1; fi
test "$(cat "$base/current/Demo.dll")" = replaced
test "$(cat "$base/previous/Demo.dll")" = first
run rollback 3
test "$(bash Snet.Deploy/services/versions.sh)" = "$(readlink "$base/current")"$'\n-\n'"$(readlink "$base/previous")"$'\n1.2.0'
echo "OK automatic release reads before deploy, after deploy and rollback"
test "$(cat "$base/current/Demo.dll")" = first
package bad
if run deploy 4; then exit 1; fi
test "$(cat "$base/current/Demo.dll")" = first
grep -q 'restart sample.service' "$trace"
echo "OK isolated deploy / preservation / rollback / failed health check"
