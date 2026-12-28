#!/usr/bin/env bash
# Isolated release switching with stubbed systemd, sudo and dotnet.
set -euo pipefail
root=$(mktemp -d)
finish() {
  if [ -n "${httpPid:-}" ]; then
    kill "$httpPid" 2>/dev/null || true
    wait "$httpPid" 2>/dev/null || true
  fi
  rm -rf -- "$root"
}
trap finish EXIT
mkdir "$root/bin" "$root/units" "$root/app"
export PATH="$root/bin:$PATH" HOME="$root/home" root
mkdir "$HOME"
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
dir="$root/units"
if [ "$1" = "--user" ]; then shift; dir="$HOME/.config/systemd/user"; fi
case "$1" in
  cat) exit 1;;
  show)
    case "$3" in
      LoadState) echo not-found ;;
      FragmentPath) echo "${fragment:-$dir/$5}" ;;
      MainPID) echo "${testPid:-1}" ;;
      NRestarts)
        if [ -e "$root/restarted" ]; then echo 1; else echo 0; fi ;;
      *) exit 1;;
    esac ;;
  start|restart) touch "$root/active" ;;
  stop) rm -f "$root/active" ;;
  enable) touch "$root/enabled" ;;
  disable)
    rm -f "$root/enabled"
    if [ "$2" = "--now" ]; then rm -f "$root/active"; fi ;;
  is-active) test -f "$root/active" && test ! -e current/fail;;
  is-enabled) test -f "$root/enabled";;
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
reject() {
  local expected=$1
  shift
  if "$@" >"$root/rejected" 2>&1; then
    echo "Expected failure: $expected" >&2
    exit 1
  fi
  grep -Fq "$expected" "$root/rejected" || { cat "$root/rejected" >&2; exit 1; }
}
# Restrict probing and package operations to fixtures.
sed 's@^for runtime in .*@for runtime in "$root/bin/dotnet"; do@' Snet.Deploy/services/runtime.sh > "$root/probe.sh"
test "$(net=30 bash "$root/probe.sh")" = "x64 - core ok ok" || test "$(net=30 bash "$root/probe.sh")" = "arm64 - core ok ok"
bash "$root/probe.sh" | grep -Fq "$root/bin/dotnet core ok ok"
echo 'echo "Microsoft.AspNetCore.App 11.0.1"' >> "$root/bin/dotnet"
bash "$root/probe.sh" | grep -Fq "$root/bin/dotnet web ok ok"
# Keep the script's own errexit behavior even when testing a failed installation.
cat > "$root/install.sh" <<'EOF'
elevate() {
    # Deliberately omit the newline to check that stages always start on a new line.
    printf '%s' "$*"
    if [[ "$1" == ./dotnet-install.sh ]]; then return "$sdk_status"; fi
}
curl() { printf curl; : > dotnet-install.sh; }
EOF
cat Snet.Deploy/services/install.sh >> "$root/install.sh"
check_install() {
    local status=0
    requested="$1" sdk_status="$2" bash "$root/install.sh" > "$root/install-trace" || status=$?
    test "$status" -eq "$2"
    # Failed installers can leave the final line unterminated.
    diff -u <(printf '%s\n' "$3") <(awk 'NF' "$root/install-trace")
}
apt_trace='SNET_INSTALL:apt-update
apt-get update -qq
SNET_INSTALL:apt-install
env DEBIAN_FRONTEND=noninteractive apt-get -y --no-remove install python3 util-linux'
sdk_trace='SNET_INSTALL:script
curl
SNET_INSTALL:sdk
./dotnet-install.sh --version latest --install-dir /usr/share/dotnet --channel 11.0'
check_install 'dotnet-sdk-11.0 python3 util-linux' 0 "$apt_trace"$'\n'"$sdk_trace"$'\nSNET_INSTALL:done'
check_install 'python3 util-linux' 0 "$apt_trace"$'\nSNET_INSTALL:done'
check_install 'dotnet-sdk-11.0' 0 "$sdk_trace"$'\nSNET_INSTALL:done'
check_install 'dotnet-sdk-11.0' 42 "$sdk_trace"
echo "OK isolated runtime detection, installation stages and failed SDK exit status"
run check 0
reject 'No managed unit' run rollback 1
test -z "$(ls -A "$base")"
test -z "$(ls -A "$root/units")"
touch "$root/not-a-directory"
scope=user base="$root/not-a-directory/app" reject 'Parent is not writable' run check 0
echo "OK preflight (including user-service parent) and no-write rollback rejection"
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
run deploy 1 | tee "$root/process-only"
grep -q 'Web access was not tested' "$root/process-only"
test "$(bash Snet.Deploy/services/versions.sh)" = "$(readlink "$base/current")"$'\n-\n-\n-'
ln -s "$root/bogus-release" "$base/previous"
if bash Snet.Deploy/services/versions.sh > "$root/unsafe"; then exit 1; fi
test -z "$(grep bogus "$root/unsafe" || true)"
rm "$base/previous"
reject 'No previous release' run rollback 3
command=restart run manage 0
grep -q '^restart sample.service$' "$trace"
unit="$root/units/sample.service"
cp "$unit" "$root/baseline"
printf 'Unrelated service\n' > "$unit"
: > "$trace"
for command in daemon-reload stop start restart reload enable disable; do
  command="$command" reject 'Unit owner mismatch' run manage 0
done
test ! -s "$trace"
cp "$root/baseline" "$unit"
fragment="$root/unrelated" command=restart reject 'Unexpected systemd fragment' run manage 0
command=stop base="$root/other" reject 'Unit owner mismatch' run manage 0
scope=user reject 'another systemd scope' run deploy 3
mv "$unit" "$root/hidden"
scope=user reject 'Destination owner mismatch' run deploy 3
mv "$root/hidden" "$unit"
(
  exec 7<"$root/units/.snet-sample.lock"
  flock -n 7
  reject 'Service is busy' run deploy 3
  command=stop reject 'Service is busy' run manage 0
)
(
  exec 7<"$base/.snet-lock"
  flock -n 7
  reject 'Directory is busy' run deploy 3
  command=stop reject 'Directory is busy' run manage 0
)
# Two clients agree the unit is free, but only the lock holder may claim it.
(
  exec 7>"$root/units/.snet-race.lock"
  flock -n 7
  base="$root/second" service=race reject 'Service is busy' run deploy 3
  test ! -e "$root/second"
)
echo "OK ownership, opposing manager, matching unit, service and destination locks"
# Compatibility with a legacy one-line marker.
echo sample > "$base/.snet-service"
run check 0
echo keep > "$base/current/appsettings.Production.json"
package second
export description="Snet Visual Monitoring Platform" restartSec=9 version="1.2.0" args="--environment Production" listen="http://127.0.0.1:7000" environment=$'NO_PROXY=localhost,127.0.0.1\nHF_HUB_OFFLINE=0' restart=always
run deploy 2
test "$(cat "$base/.snet-service")" = $'sample\nsystem '"$user"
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
test "$(ls "$base/releases" | wc -l)" -eq 2
test "$(cat "$base/current/Demo.dll")" = replaced
test "$(cat "$base/previous/Demo.dll")" = first
run rollback 3
grep -Fxq 'Restart=no' "$unit"
test "$(bash Snet.Deploy/services/versions.sh)" = "$(readlink "$base/current")"$'\n-\n'"$(readlink "$base/previous")"$'\n1.2.0'
echo "OK automatic release reads before deploy, after deploy and rollback"
test "$(cat "$base/current/Demo.dll")" = first
package bad
if run deploy 4; then exit 1; fi
test "$(cat "$base/current/Demo.dll")" = first
grep -q 'restart sample.service' "$trace"
echo "OK isolated deploy / preservation / rollback / failed health check"

restoreConfiguration=1 run rollback 7
grep -Fxq 'Restart=no' "$unit"
grep -Fxq 'Environment="ASPNETCORE_URLS=http://127.0.0.1:7000"' "$unit"
test "$(cat "$base/current/Demo.dll")" = replaced
package third
version=3.0.0 restart=always listen=http://127.0.0.1:9000 enable=disable run deploy 8
grep -Fxq 'Restart=always' "$unit"
test ! -e "$root/enabled"
test "$(cat "$base/releases/$(printf '%032d' 1)/appsettings.Production.json")" = keep
restoreConfiguration=1 run rollback 9
grep -Fxq 'Restart=no' "$unit"
grep -Fxq 'Environment="ASPNETCORE_URLS=http://127.0.0.1:7000"' "$unit"
test -e "$root/enabled"
test "$(cat "$base/current/Demo.dll")" = replaced
snapshot="$root/units/.snet-sample.previous"
mv "$snapshot" "$root/saved"
restoreConfiguration=1 reject 'No matching unit snapshot' run rollback 10
test "$(cat "$base/current/Demo.dll")" = replaced
mv "$root/saved" "$snapshot"
echo "OK program-only rollback, full unit restore and custom file retention"

touch "$root/restarted"
reject 'Service failed or restarted' run deploy 11
rm "$root/restarted"
test "$(cat "$base/current/Demo.dll")" = replaced
test ! -d "$base/releases/$(printf '%032d' 11)"
printf 'Invalid zip' > "$archive"
reject 'BadZipFile' run deploy 12
test ! -d "$base/releases/$(printf '%032d' 12)"
echo "OK restart loop rejected and failed staging release removed"

# Simulate cancellation immediately after retiring an identical version.
sed '/^    cleanup_release "\$old" retired/a\    kill -TERM "$$"' "$root/run.sh" > "$root/signal.sh"
package committed
action=deploy id="$(printf '%032d' 13)" reject 'Replaced version' bash "$root/signal.sh"
test -e "$root/active"
test "$(cat "$base/current/Demo.dll")" = committed
test ! -d "$base/releases/$(printf '%032d' 5)"
echo "OK signal after commit cannot restore a retired release"

# Actual loopback listener; systemctl remains a stub for every test.
python3 - "$root" <<'PY' &
import http.server,pathlib,sys
root=pathlib.Path(sys.argv[1])
class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response({'/redirect':302, '/forbidden':403}.get(self.path,204))
        self.end_headers()
        if self.path == '/restart':
            (root/'restarted').touch()
    def log_message(self,*args): pass
server=http.server.HTTPServer(('127.0.0.1',0),Handler)
(root/'port').write_text(str(server.server_port))
server.serve_forever()
PY
httpPid=$!
for attempt in {1..100}; do [ -s "$root/port" ] && break; sleep .05; done
url="http://127.0.0.1:$(cat "$root/port")"
package web
version=4.0.0 testPid=$httpPid health="$url/ok" run deploy 14 | tee "$root/probe-ok"
grep -q 'Loopback health check passed: HTTP 204' "$root/probe-ok"
test "$(cat "$base/current/Demo.dll")" = web
test ! -d "$base/releases/$(printf '%032d' 8)"
health="$url/ok" testPid=$$ reject 'does not belong' run deploy 15
health="$url/redirect" testPid=$httpPid reject 'HTTP health check failed: HTTP 302' run deploy 16
health="$url/forbidden" testPid=$httpPid reject 'HTTP health check failed: HTTP 403' run deploy 21
grep -Fq 'Check health endpoint access policy' "$root/rejected"
test "$(cat "$base/current/Demo.dll")" = web
health="$url/restart" testPid=$httpPid reject 'Service failed or restarted' run deploy 17
rm "$root/restarted"
test "$(cat "$base/current/Demo.dll")" = web
test "$(cat "$base/previous/Demo.dll")" = committed
test "$(ls "$base/releases" | wc -l)" -eq 3
echo "OK systemd only, HTTP 204, 302 and 403 rejection, wrong process, post-response restart, bounded clean history"

package isolated
(
  export base="$root/new-path/isolated" service=isolated scope=user
  run check 0
  test ! -e "$base"
  run deploy 18
  grep -Fxq 'WantedBy=default.target' "$HOME/.config/systemd/user/isolated.service"
  ! grep -q '^User=' "$HOME/.config/systemd/user/isolated.service"
  command=restart run manage 0
  scope=system reject 'another systemd scope' run check 0
)
(
  export base="$root/new-system-path/other" service=other
  run deploy 19
  test "$(cat "$base/current/Demo.dll")" = isolated
  test "$(stat -c '%U' "$base")" = "$user"
  # An edit may preserve length and restore mtime (some deployment tools do this).
  old="$(readlink "$base/current")"
  cp -p "$base/current/Demo.dll" "$root/timestamp"
  printf 'modified' > "$base/current/Demo.dll"
  touch -r "$root/timestamp" "$base/current/Demo.dll"
  run deploy 20
  test "$(cat "$base/$old/Demo.dll")" = modified
  test "$(cat "$base/current/Demo.dll")" = isolated
)
echo "OK fresh user and system destinations, user management and reverse scope guard"
