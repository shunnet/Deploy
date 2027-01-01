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
export PATH="$root/bin:$PATH" HOME="$root/home" TMPDIR="$root" root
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
      ActiveState)
        if [ "$4" = -p ]; then echo 'ActiveState=active'; exit 0; fi
        if [ -e "$root/unreadable-state" ]; then echo inactive; exit 1; fi
        if [ -e "$root/active" ]; then echo active; else echo inactive; fi ;;
      UnitFileState)
        if [ -e "$root/enabled" ]; then echo enabled; else echo disabled; fi ;;
      MainPID) echo "${testPid:-1}" ;;
      NRestarts)
        if [ -e "$root/restart-next" ]; then
          mv "$root/restart-next" "$root/restarted"
          echo 0
          exit 0
        fi
        if [ -e "$root/restarted" ]; then echo 1; else echo 0; fi ;;
      *) exit 1;;
    esac ;;
  start|restart)
    if [ -e "$root/change-on-start" ] && [ -e current/fail ]; then
      echo 'failed deployment' > current/config/site/.private.ini || exit 1
    fi
    touch "$root/active" ;;
  stop)
    if [ -e "$root/refuse-stop" ]; then echo 'Stop rejected by fixture' >&2; exit 1; fi
    # Emulate the application's final write during graceful shutdown.
    if [ -f "$root/flush-on-stop" ]; then
      mv "$root/flush-on-stop" "$base/current/data/live.db" || exit 1
    fi
    rm -f "$root/active" ;;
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
    if sys.argv[2] in ('second','third'):
        z.writestr('config/site/default.json','factory')
        z.writestr('appsettings.Production.json','packaged')
    if sys.argv[2]=='clash': z.writestr('config','not a directory')
    if sys.argv[2]=='reserved': z.writestr('.snet-version','forged')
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
inspect_expect() {
  local expected="SNET_INSPECT $1 $2 $3"
  if [ "$1" = clean ]; then expected+=" $4"; fi
  action=inspect bash "$root/run.sh" > "$root/inspection"
  test "$(head -n 1 "$root/inspection")" = "$expected" ||
    { echo "Expected $expected"; cat "$root/inspection"; exit 1; }
}
# SIGKILL bypasses every cleanup hook. Only persisted state survives the next shell.
interrupt() {
  local result=0
  awk -v at="$3" '{print} $0==at {print "kill -KILL \"$$\""; found++} END {exit found!=1}' \
      "$root/run.sh" > "$root/abrupt.sh"
  action="$1" id="$(printf '%032d' "$2")" bash "$root/abrupt.sh" > "$root/killed" 2>&1 || result=$?
  test "$result" = 137 || { cat "$root/killed"; exit 1; }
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
base="$root/uncreated" inspect_expect clean - - -
base="$root/uncreated" expectedHead="$(printf '%032d' 71)" reject 'Deployment head changed' run deploy 72
test ! -e "$root/uncreated"
inspect_expect clean - - -
run check 0 > "$root/check-output"
grep -Fxq SNET_PREFLIGHT_OK "$root/check-output"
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
initial="releases/$(printf '%032d' 1)"
test "$(readlink "$base/current")" = "$initial"
test "$(bash Snet.Deploy/services/versions.sh)" = "$(readlink "$base/current")"$'\n-\n-\n-'
ln -s "$root/bogus-release" "$base/previous"
if bash Snet.Deploy/services/versions.sh > "$root/unsafe"; then exit 1; fi
test -z "$(grep bogus "$root/unsafe" || true)"
rm "$base/previous"
reject 'No previous release' run rollback 3
command=restart run manage 0
verifyChange=1 command=stop run manage 0
test ! -f "$root/active"
verifyChange=1 command=start run manage 0
test -f "$root/active"
run diagnose 0
touch "$root/restart-next"
reject 'Service failed or restarted' run diagnose 0
# A prior restart does not make a stable service unhealthy during a read-only check.
run diagnose 0
verifyChange=1 command=restart reject 'Service failed or restarted' run manage 0
rm "$root/restarted"
test "$(digestEntry=Demo.dll bash Snet.Deploy/services/versions.sh | tail -1)" = "$(sha256sum "$base/current/Demo.dll" | cut -d ' ' -f 1)"
echo 'OK maintenance stop, start, health, restart loop and live release digest'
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
  inspect_expect busy - -
  reject 'Service is busy' run deploy 3
  command=stop reject 'Service is busy' run manage 0
)
(
  exec 7<"$base/.snet-lock"
  flock -n 7
  inspect_expect busy - -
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
mkdir -p "$base/current/config/site" "$base/current/data/空 目录"
echo old > "$base/current/config/site/default.json"
echo custom > "$base/current/config/site/.private.ini"
echo stale > "$base/current/data/live.db"
printf 'final\000state\n' > "$root/flush-on-stop"
chmod 600 "$root/flush-on-stop"
touch -d '@1672531200' "$root/flush-on-stop"
cp -p "$root/flush-on-stop" "$root/expected-state"
check_runtime_data() {
  local dir="$base/current"
  test "$(cat "$dir/config/site/default.json")" = factory
  test "$(cat "$dir/config/site/.private.ini")" = custom
  test -d "$dir/data/空 目录"
  cmp "$root/expected-state" "$dir/data/live.db"
  test "$(stat -c '%a %Y' "$dir/data/live.db")" = '600 1672531200'
  test ! "$dir/data/live.db" -ef "$base/$initial/data/live.db"
}
package second
export description="Snet Visual Monitoring Platform" restartSec=9 version="1.2.0" args="--environment Production" listen="http://127.0.0.1:7000" environment=$'NO_PROXY=localhost,127.0.0.1\nHF_HUB_OFFLINE=0' restart=always
run deploy 2
test "$(readlink "$base/current")" = releases/1.2.0
test "$(readlink "$base/previous")" = "$initial"
test "$(cat "$base/current/.snet-version")" = '1.2.0'
test ! -e "$root/flush-on-stop"
check_runtime_data
echo 'OK legacy GUID to named release, package precedence and independent copy of data flushed at stop'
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
cp "$root/units/.snet-sample.previous" "$root/snapshot-before"
run deploy 5
test "$(readlink "$base/current")" = releases/1.2.0
test "$(readlink "$base/previous")" = "$initial"
cmp "$root/snapshot-before" "$root/units/.snet-sample.previous"
test "$(bash Snet.Deploy/services/versions.sh)" = "$(readlink "$base/current")"$'\n1.2.0\n'"$(readlink "$base/previous")"$'\n-'
# With preserve=0, a packaged production file wins only when the ZIP includes it.
test "$(cat "$base/current/appsettings.Production.json")" = keep
check_runtime_data
grep -Fxq 'Restart=no' "$root/units/sample.service"
test "$(cat "$base/current/Demo.dll")" = replaced
test "$(cat "$base/previous/Demo.dll")" = first
test "$(ls "$base/releases" | wc -l)" -eq 2
package bad
cp "$unit" "$root/before-failure.service"
enable=disable listen=http://127.0.0.1:9090 reject 'Service failed or restarted' run deploy 6
grep -Fq 'Previous state restored' "$root/rejected"
test "$(readlink "$base/current")" = releases/1.2.0
test "$(readlink "$base/previous")" = "$initial"
test -e "$root/active"
test -e "$root/enabled"
cmp "$root/before-failure.service" "$unit"
cmp "$root/snapshot-before" "$root/units/.snet-sample.previous"
check_runtime_data
test "$(ls "$base/releases" | wc -l)" -eq 2
test "$(cat "$base/current/Demo.dll")" = replaced
test "$(cat "$base/previous/Demo.dll")" = first
touch "$root/change-on-start"
reject 'Service failed or restarted' run deploy 40
rm "$root/change-on-start"
grep -Fq 'Previous state restored' "$root/rejected"
test "$(cat "$base/backups/$(printf '%032d' 40)/config/site/.private.ini")" = 'failed deployment'
check_runtime_data
test -e "$root/active"
echo "OK writes by a failed release stay separate from the restored original data"
run rollback 3
grep -Fxq 'Restart=no' "$unit"
test "$(bash Snet.Deploy/services/versions.sh)" = "$(readlink "$base/current")"$'\n-\n'"$(readlink "$base/previous")"$'\n1.2.0'
echo "OK automatic release reads before deploy, after deploy and rollback"
test "$(cat "$base/current/Demo.dll")" = first
cp "$unit" "$root/before-previous.service"
cp "$root/units/.snet-sample.previous" "$root/before-previous.snapshot"
package bad
reject 'Service failed or restarted' run deploy 4
test "$(readlink "$base/current")" = "$initial"
test "$(readlink "$base/previous")" = releases/1.2.0
test "$(cat "$base/previous/Demo.dll")" = replaced
cmp "$root/before-previous.service" "$unit"
cmp "$root/before-previous.snapshot" "$root/units/.snet-sample.previous"
test "$(cat "$base/current/Demo.dll")" = first
grep -q 'restart sample.service' "$trace"
echo "OK isolated deploy / preservation / rollback / failed health check"

restoreConfiguration=1 run rollback 7
grep -Fxq 'Restart=no' "$unit"
grep -Fxq 'Environment="ASPNETCORE_URLS=http://127.0.0.1:7000"' "$unit"
test "$(cat "$base/current/Demo.dll")" = replaced
package third
version=3.0.0 restart=always listen=http://127.0.0.1:9000 enable=disable run deploy 8
test "$(readlink "$base/current")" = releases/3.0.0
test "$(cat "$base/current/appsettings.Production.json")" = packaged
check_runtime_data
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
test "$(readlink "$base/current")" = releases/1.2.0
test "$(readlink "$base/previous")" = releases/3.0.0
test ! -e "$base/backups/$(printf '%032d' 11)"
check_runtime_data
printf 'Invalid zip' > "$archive"
reject 'BadZipFile' run deploy 12
test "$(cat "$base/current/Demo.dll")" = replaced
test "$(cat "$base/previous/Demo.dll")" = third
test ! -e "$base/backups/$(printf '%032d' 12)"
check_runtime_data
echo "OK restart loop rejected and failed staging release removed"

package interrupted
touch "$root/unreadable-state"
reject 'Cannot determine original service state' run deploy 38
rm "$root/unreadable-state"
test -e "$root/active"
test ! -e "$base/backups/$(printf '%032d' 38)"
test "$(cat "$base/current/Demo.dll")" = replaced
check_runtime_data
echo "OK unreadable service state aborts without stopping or replacing the active version"

sed 's/if shutil.disk_usage(root).free < required + 67108864:/if 0 < required + 67108864:/' "$root/run.sh" > "$root/low-space.sh"
action=deploy id="$(printf '%032d' 39)" reject 'Insufficient disk space for retained files' bash "$root/low-space.sh"
grep -Fq 'Previous state restored' "$root/rejected"
test -e "$root/active"
test ! -e "$base/backups/$(printf '%032d' 39)"
test "$(cat "$base/current/Demo.dll")" = replaced
check_runtime_data
echo "OK insufficient space for runtime data restores the original service"

touch "$root/refuse-stop"
reject 'Stop rejected by fixture' run deploy 34
rm "$root/refuse-stop"
test -e "$root/active"
test ! -e "$base/backups/$(printf '%032d' 34)"
test "$(cat "$base/current/Demo.dll")" = replaced
check_runtime_data
sed '/^ *manage stop "\$service.service"$/a\echo stopped-signal; kill -TERM "$$"' "$root/run.sh" > "$root/stopped.sh"
action=deploy id="$(printf '%032d' 35)" reject stopped-signal bash "$root/stopped.sh"
grep -Fq 'Previous state restored' "$root/rejected"
test -e "$root/active"
test ! -e "$base/backups/$(printf '%032d' 35)"
test "$(cat "$base/current/Demo.dll")" = replaced
check_runtime_data
echo "OK stop refusal and termination after stop preserve data and running state"

# A termination immediately after the directory exchange must undo the swap.
sed '/^phase=switching$/i\echo exchanged-signal; kill -TERM "$$"' "$root/run.sh" > "$root/exchanged.sh"
action=deploy id="$(printf '%032d' 32)" reject exchanged-signal bash "$root/exchanged.sh"
grep -Fq 'Previous state restored' "$root/rejected"
test -e "$root/active"
test ! -e "$base/backups/$(printf '%032d' 32)"
test "$(cat "$base/current/Demo.dll")" = replaced
test "$(cat "$base/previous/Demo.dll")" = third
check_runtime_data
echo "OK cancellation during a same-version exchange restores the original tree"

# Simulate cancellation immediately after committing the replacement.
sed '/^phase=committed$/a\echo committed-signal; kill -TERM "$$"' "$root/run.sh" > "$root/signal.sh"
package committed
action=deploy id="$(printf '%032d' 13)" reject committed-signal bash "$root/signal.sh"
test -e "$root/active"
test "$(cat "$base/current/Demo.dll")" = committed
test "$(readlink "$base/current")" = releases/1.2.0
check_runtime_data
echo "OK signal after commit cannot restore a superseded release"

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
test "$(readlink "$base/current")" = releases/4.0.0
test ! -d "$base/releases/3.0.0"
check_runtime_data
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
  test "$(readlink "$base/current")" = "$old"
  test "$(cat "$base/backups/$(printf '%032d' 20)/Demo.dll")" = modified
  test "$(cat "$base/current/Demo.dll")" = isolated
)
echo "OK fresh user and system destinations, user management and reverse scope guard"

# A pre-upgrade client recorded a known version in a GUID directory.
(
  export base="$root/legacy" service=legacy
  package legacy
  version='' run deploy 22
  legacy="releases/$(printf '%032d' 22)"
  test "$(readlink "$base/current")" = "$legacy"
  export version='2.0.0-rc.1+site_1'
  echo "$version" > "$base/current/.snet-version"
  mkdir "$base/current/config"
  echo site > "$base/current/config/site.ini"
  package upgrade
  run deploy 23
  test "$(readlink "$base/current")" = "releases/$version"
  test "$(bash Snet.Deploy/services/versions.sh)" = "releases/$version"$'\n'"$version"$'\n-\n-'
  test "$(cat "$base/current/config/site.ini")" = site
  test "$(cat "$base/$legacy/config/site.ini")" = site
  test "$(cat "$base/current/Demo.dll")" = upgrade
  cp "$root/units/legacy.service" "$root/legacy.before"

  package clash
  reject 'File type conflict' run deploy 24
  test -e "$root/active"
  package reserved
  reject 'Reserved deployment file' run deploy 25
  package newer
  ln -s "$root/expected-state" "$base/current/config/link"
  reject 'Unsupported release entry' run deploy 26
  test -L "$base/current/config/link"
  rm "$base/current/config/link"
  mkdir "$base/releases/9.9.9"
  echo unrelated > "$base/releases/9.9.9/note"
  version=9.9.9 reject 'Release directory conflict' run deploy 27
  test "$(cat "$base/releases/9.9.9/note")" = unrelated
  test "$(readlink "$base/current")" = "releases/$version"
  test ! -L "$base/previous"
  test "$(cat "$base/current/Demo.dll")" = upgrade
  test "$(cat "$base/current/config/site.ini")" = site
  cmp "$root/legacy.before" "$root/units/legacy.service"
  test -e "$root/active"
  command=stop run manage 0
  command=disable run manage 0
  package bad
  reject 'Service failed or restarted' run deploy 33
  test ! -e "$root/active"
  test ! -e "$root/enabled"
  test "$(cat "$base/current/Demo.dll")" = upgrade
  test "$(cat "$base/current/config/site.ini")" = site
  cmp "$root/legacy.before" "$root/units/legacy.service"
)
echo "OK GUID migration, reserved files, type conflicts, symlinks, unrelated releases and stopped service recovery"

# Reusing the previous version slot must merge from current, never from that stale slot.
(
  export base="$root/reuse" service=reuse
  package v1
  version=1.0 run deploy 28
  echo outdated > "$base/current/site.ini"
  package v2
  version=2.0 run deploy 29
  echo latest > "$base/current/site.ini"
  package v1-new
  version=1.0 run deploy 30
  test "$(readlink "$base/current")" = releases/1.0
  test "$(readlink "$base/previous")" = releases/2.0
  test "$(cat "$base/current/Demo.dll")" = v1-new
  test "$(cat "$base/current/site.ini")" = latest
  test "$(cat "$base/backups/$(printf '%032d' 30)/site.ini")" = outdated
  echo changed > "$base/current/site.ini"
  test "$(cat "$base/previous/site.ini")" = latest
  restoreConfiguration=1 run rollback 31
  test "$(cat "$base/current/Demo.dll")" = v2
  test "$(cat "$base/current/site.ini")" = latest
)
echo "OK previous version replacement, local backup, inherited current state and isolated rollback"

# Exercise a real on-disk SQLite file and nested, non-ASCII site paths in a single update.
(
  export base="$root/bulk" service=bulk
  package first
  run deploy 36
  python3 - "$base/current" <<'PY'
import pathlib, sqlite3, sys
root = pathlib.Path(sys.argv[1]) / '现场参数'
root.mkdir()
(root / 'model.bin').write_bytes(bytes(range(256)) * 8192)
with sqlite3.connect(root / 'site.db') as db:
    db.execute('CREATE TABLE counts (id INTEGER PRIMARY KEY, value TEXT)')
    for i in range(256):
        folder = root / f'line {i % 16}'
        folder.mkdir(exist_ok=True)
        value = f'相机 {i}'
        (folder / f'{i}.ini').write_text(value, encoding='utf-8')
        db.execute('INSERT INTO counts VALUES(?, ?)', (i, value))
db.close()
PY
  package updated
  run deploy 37
  test "$(cat "$base/current/Demo.dll")" = updated
  saved="$base/backups/$(printf '%032d' 37)/现场参数"
  diff -r "$saved" "$base/current/现场参数"
  test ! "$saved/model.bin" -ef "$base/current/现场参数/model.bin"
  python3 - "$base/current/现场参数/site.db" <<'PY'
import pathlib, sqlite3, sys
db = sqlite3.connect(pathlib.Path(sys.argv[1]).as_uri() + '?mode=ro', uri=True)
assert db.execute('PRAGMA integrity_check').fetchone() == ('ok',)
assert db.execute('SELECT COUNT(*) FROM counts').fetchone() == (256,)
db.close()
PY
)
echo "OK 256 nested site files, independent 2 MiB model and SQLite integrity after a same-version deployment"

# Crash recovery uses the same service locks, no cached shell state or mutable
# package-supplied unit. These tests run with both manager scopes stubbed.
(
  export base="$root/power-loss" service=powerloss version=1.0 scope=user description=original
  manager="$HOME/.config/systemd/user"
  journal="$manager/.snet-$service.transaction"
  unit="$manager/$service.service"
  snapshot="$manager/.snet-$service.previous"
  receipt="$manager/.snet-$service.receipt"
  serial() { printf '%032d' "$1"; }
  confirmed() (
    cd "$base/current"
    export testPid=$BASHPID
    inspect_expect clean "$(serial "$1")" - "$(serial "$1")"
  )
  package initial
  interrupt deploy 70 'manage restart "$service.service"'
  inspect_expect pending - "$(serial 70)"
  for operation in check deploy rollback manage; do
    command=restart reject 'Unfinished transaction' run "$operation" 80
  done
  reject 'Transaction changed' run recover 80
  run recover 70
  test ! -e "$unit" && test ! -L "$base/current"
  test ! -e "$journal"
  test "$(cat "$base/backups/$(serial 70)/Demo.dll")" = initial
  inspect_expect clean - - -
  reject 'No pending transaction' run recover 70

  # Both clients saw no head. A competing deployment commits between the
  # first client's preflight and lock acquisition; only the winner may publish.
  sed '/^# Lock the service as well as the directory/i\action=deploy id="$(printf "%032d" 71)" expectedHead=- bash "$root/run.sh"' \
    "$root/run.sh" > "$root/competitor.sh"
  action=deploy id="$(serial 80)" expectedHead=- reject 'Deployment head changed' bash "$root/competitor.sh"
  test ! -e "$base/backups/$(serial 80)"
  confirmed 71
  expectedHead='' reject 'Invalid expected deployment head' run deploy 80
  expectedHead=ABCDEF0123456789abcdef0123456789 reject 'Invalid expected deployment head' run deploy 80
  inspect_expect clean - - "$(serial 71)"
  (cd "$base/current"; export testPid=$BASHPID
   echo changed > Demo.dll
   inspect_expect clean - - "$(serial 71)"
   printf initial > Demo.dll)
  confirmed 71
  cp "$unit" "$root/power-original"
  cp "$receipt" "$root/power-original.receipt"
  printf 'broken\n' >> "$receipt"
  inspect_expect manual - -
  expectedHead="$(serial 71)" reject 'Invalid deployment receipt' run deploy 72
  command=stop reject 'Invalid deployment receipt' run manage 0
  test -f "$root/active"
  cp "$root/power-original.receipt" "$receipt"
  echo preserve > "$base/current/site"
  package update
  expectedHead="$(serial 71)" interrupt deploy 72 '    manage stop "$service.service"'
  test ! -f "$root/active"
  inspect_expect pending - "$(serial 72)"
  test ! -f "$root/active"
  run recover 72
  test -f "$root/active"
  confirmed 71
  cmp "$receipt" "$root/power-original.receipt"

  interrupt deploy 73 '    move_release "$stage" "$dest" "$replace"'
  test "$(cat "$base/current/Demo.dll")" = update
  stage="$base/backups/$(serial 73)"
  test "$(cat "$stage/Demo.dll")" = initial
  inspect_expect pending - "$(serial 73)"
  cp "$journal" "$root/record"
  printf 'broken\n' >> "$journal"
  inspect_expect manual - -
  reject 'Transaction, release' run recover 73
  cp "$root/record" "$journal"
  mv "$stage" "$root/swapped"
  ln -s "$root/swapped" "$stage"
  inspect_expect manual - -
  reject 'Transaction, release' run recover 73
  rm "$stage"
  mv "$root/swapped" "$stage"
  echo '# manual edit' >> "$unit"
  inspect_expect manual - -
  reject 'Transaction, release' run recover 73
  cmp "$journal" "$root/record"
  test "$(cat "$base/current/Demo.dll")" = update
  cp "$root/power-original" "$unit"
  echo altered > "$stage/Demo.dll"
  inspect_expect manual - -
  reject 'Transaction, release' run recover 73
  printf initial > "$stage/Demo.dll"
  interrupt recover 73 '    switch_link "$previous" previous || failed=1'
  inspect_expect pending - "$(serial 73)"
  run recover 73
  confirmed 71
  test "$(cat "$base/current/site")" = preserve
  test "$(cat "$stage/Demo.dll")" = update
  cmp "$unit" "$root/power-original"

  export version=2.0 description=next enable=disable
  interrupt deploy 74 '    switch_link "$old" previous'
  inspect_expect pending - "$(serial 74)"
  test "$(readlink "$base/previous")" = releases/1.0
  test ! -f "$root/enabled"
  run recover 74
  confirmed 71
  test ! -L "$base/previous"
  test ! -e "$snapshot"
  cmp "$unit" "$root/power-original"
  test -f "$root/enabled"
  interrupt deploy 75 'admin mv -Tf -- "$journal" "$receipt"'
  confirmed 75
  test ! -e "$journal"
  reject 'No pending transaction' run recover 75
  cp "$unit" "$root/power-new"
  cp "$snapshot" "$root/power-snapshot"
  command=stop run manage 0
  inspect_expect clean - - "$(serial 75)"
  expectedHead=- reject 'Deployment head changed' run deploy 80
  test ! -f "$root/active"
  restoreConfiguration=1 interrupt rollback 76 '    switch_link "$old" previous'
  inspect_expect pending - "$(serial 76)"
  run recover 76
  test ! -f "$root/active"
  test ! -f "$root/enabled"
  cmp "$unit" "$root/power-new"
  cmp "$snapshot" "$root/power-snapshot"
  test "$(cat "$base/current/Demo.dll")" = update
  test "$(cat "$base/previous/Demo.dll")" = initial
  command=start run manage 0
  confirmed 75
  run rollback 77
  (cd "$base/current"; export testPid=$BASHPID; inspect_expect clean - - "$(serial 77)")
  expectedHead="$(serial 75)" reject 'Deployment head changed' run deploy 80
  test "$(cat "$base/current/Demo.dll")" = initial
  echo 'OK deployment head under lock, missing head, competing commit, stopped service and rollback'
  echo 'OK SIGKILL, read-only inspection, unit and backup mismatch, recovery retry, durable commit and rollback'
)

# A successful deployment is the only time the tool may prune registered backups.
(
  unset backupLimit
  export base="$root/retention" service=retention version=2.0 description=running
  unit="$root/units/retention.service"
  snapshot="$root/units/.snet-retention.previous"
  index="$base/backups/.snet-backups.json"
  backup_path() { printf '%s/backups/%032d' "$base" "$1"; }
  update_site() {
    # Each outgoing directory contains a real change, so it must be archived.
    echo "site-$1" > "$base/current/config/site/.private.ini"
    package "build-$1"
    run deploy "$1"
  }

  package original
  version=1.0 description=original run deploy 41
  cp "$unit" "$root/original.unit"
  mkdir -p "$base/current/config/site"
  echo baseline > "$base/current/config/site/.private.ini"
  package running
  run deploy 42
  cp "$snapshot" "$root/expected.snapshot"
  cp "$unit" "$root/running.unit"
  # The oldest backup has the highest ID and a future mtime. Neither orders backups.
  touch -d '2035-01-01 UTC' "$base/current"
  update_site 55
  backupLimit=0 update_site 53
  backupLimit=100 update_site 54
  for n in 55 53 54; do
    test "$(cat "$(backup_path "$n")/config/site/.private.ini")" = "site-$n"
  done
  # A complete lookalike, a link to an active release and a manual folder are not registered.
  cp -a "$(backup_path 55)" "$(backup_path 43)"
  ln -s "$base/current" "$(backup_path 44)"
  mkdir "$base/backups/manual"
  echo keep > "$base/backups/manual/note"
  for limit in -1 101 invalid; do
    backupLimit="$limit" reject 'Invalid backup retention' run deploy 45
  done
  test "$(cat "$base/current/Demo.dll")" = build-54
  backupLimit=2 update_site 52
  test ! -e "$(backup_path 55)"
  test ! -e "$(backup_path 53)"
  test "$(cat "$(backup_path 54)/config/site/.private.ini")" = site-54
  test "$(cat "$(backup_path 52)/config/site/.private.ini")" = site-52
  test "$(cat "$(backup_path 43)/config/site/.private.ini")" = site-55
  test -L "$(backup_path 44)"
  test "$(cat "$base/backups/manual/note")" = keep
  cmp "$snapshot" "$root/expected.snapshot"
  echo "OK disabled and bounded retention, registration order, untouched legacy and unrelated backups"

  # Even a failed candidate that writes data is archived without pruning on recovery.
  package bad
  touch "$root/change-on-start"
  backupLimit=1 reject 'Service failed or restarted' run deploy 56
  rm "$root/change-on-start"
  grep -Fq 'Previous state restored' "$root/rejected"
  test "$(cat "$base/current/Demo.dll")" = build-52
  test "$(cat "$base/current/config/site/.private.ini")" = site-52
  test "$(cat "$(backup_path 56)/config/site/.private.ini")" = 'failed deployment'
  test -d "$(backup_path 54)"
  test -d "$(backup_path 52)"
  cmp "$unit" "$root/running.unit"
  cmp "$snapshot" "$root/expected.snapshot"
  backupLimit=1 restoreConfiguration=1 run rollback 57
  test "$(cat "$base/current/Demo.dll")" = original
  test "$(cat "$base/previous/Demo.dll")" = build-52
  cmp "$unit" "$root/original.unit"
  backupLimit=1 restoreConfiguration=1 run rollback 58
  cmp "$unit" "$root/running.unit"
  test -d "$(backup_path 54)"
  test -d "$(backup_path 52)"
  test -d "$(backup_path 56)"
  # No local changes this time. A lower limit must still apply to existing backups.
  package clean
  backupLimit=1 run deploy 59
  test ! -e "$(backup_path 59)"
  test ! -e "$(backup_path 54)"
  test ! -e "$(backup_path 52)"
  test -d "$(backup_path 56)"
  test "$(cat "$base/current/Demo.dll")" = clean
  test "$(cat "$base/previous/Demo.dll")" = original
  cmp "$snapshot" "$root/expected.snapshot"
  echo "OK recovery and manual rollback never prune, and the next clean deployment applies a lower limit"

  # Simulate interrupted recovery. The old release in staging must remain outside retention.
  sed '/^recover() {/a\    return 1' "$root/run.sh" > "$root/incomplete.sh"
  package bad
  backupLimit=1 action=deploy id="$(printf '%032d' 60)" reject 'Recovery incomplete' bash "$root/incomplete.sh"
  test "$(cat "$(backup_path 60)/Demo.dll")" = clean
  test -d "$(backup_path 56)"
  test "$(cat "$base/current/Demo.dll")" = bad
  inspect_expect pending - "$(printf '%032d' 60)"
  reject 'Unfinished transaction' run deploy 61
  run recover 60
  test "$(cat "$base/current/Demo.dll")" = clean
  test "$(cat "$(backup_path 60)/Demo.dll")" = bad
  backupLimit=1 update_site 61
  backupLimit=1 update_site 62
  test ! -e "$(backup_path 56)"
  test ! -e "$(backup_path 61)"
  test -d "$(backup_path 62)"
  test "$(cat "$(backup_path 60)/Demo.dll")" = bad

  # A replaced registered directory and a damaged registry must never lead to unsafe deletion.
  mv "$(backup_path 62)" "$root/saved-62"
  ln -s "$base/previous" "$(backup_path 62)"
  backupLimit=1 update_site 63
  test -L "$(backup_path 62)"
  test "$(cat "$base/previous/Demo.dll")" = original
  test -d "$(backup_path 63)"

  # Simulate a release mounted from a backup, without requiring mount privileges.
  # A skipped pass must leave its newly archived backup registered for the next pass.
  sed '/^            mount = os.fsdecode(raw)$/a\            mount = base + "/releases/1.0"' "$root/run.sh" > "$root/mounted.sh"
  echo site-65 > "$base/current/config/site/.private.ini"
  package build-65
  backupLimit=1 action=deploy id="$(printf '%032d' 65)" bash "$root/mounted.sh" > "$root/mounted-warning" 2>&1
  grep -Fq 'Mounted release tree' "$root/mounted-warning"
  test -d "$(backup_path 63)"
  test -d "$(backup_path 65)"
  grep -Fq "$(printf '%032d' 65)" "$index"
  sed 's/^            shutil.rmtree(name)$/            raise OSError("cleanup interrupted")/' "$root/run.sh" > "$root/cleanup-error.sh"
  echo site-66 > "$base/current/config/site/.private.ini"
  package build-66
  backupLimit=1 action=deploy id="$(printf '%032d' 66)" bash "$root/cleanup-error.sh" > "$root/delete-warning" 2>&1
  grep -Fq 'cleanup interrupted' "$root/delete-warning"
  grep -Fq "$(printf '%032d' 66)" "$index"
  test -d "$(backup_path 63)"
  test -d "$(backup_path 65)"
  test -d "$(backup_path 66)"
  backupLimit=1 update_site 67
  test ! -e "$(backup_path 63)"
  test ! -e "$(backup_path 65)"
  test ! -e "$(backup_path 66)"
  test -d "$(backup_path 67)"
  echo "OK mounted releases and interrupted cleanup defer pruning until a safe deployment"

  printf '{broken\n' > "$index"
  backupLimit=1 update_site 64 > "$root/retention-warning" 2>&1
  grep -Fq 'Backup cleanup skipped' "$root/retention-warning"
  test -d "$(backup_path 67)"
  test -d "$(backup_path 64)"
  test "$(cat "$base/current/Demo.dll")" = build-64
  test "$(cat "$base/previous/Demo.dll")" = original
  cmp "$snapshot" "$root/expected.snapshot"
  test -e "$root/active"
  echo "OK incomplete recovery, replaced backup links and invalid registry preserve data and live services"
)
