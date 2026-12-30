#!/usr/bin/env bash
# Only use local fixtures. Never query the workstation journal, GPU or service manager.
set -euo pipefail
script=Snet.Deploy/services/maintenance.sh
root=$(mktemp -d)
trap 'rm -rf -- "$root"' EXIT
export PATH="$root:$PATH"
cat > "$root/journalctl" <<'EOF'
#!/usr/bin/env bash
case "$*" in
    *'--since @500 --until @700'*) ;;
    *) exit 5 ;;
esac
case "$*" in
    *'--user -u fixture.service'*) echo app-log;;
    *' -u '*) exit 6 ;;
    *) head -c 140000 /dev/zero | tr '\0' 'x'; echo system-log;;
esac
exit "${fixtureExit:-0}"
EOF
cat > "$root/systemctl" <<'EOF'
#!/usr/bin/env bash
case "$*" in
    '--user show '*'fixture.service') echo MainPID=10;;
    '--user is-active fixture.service') echo active ;;
    *) exit 4 ;;
esac
EOF
cat > "$root/nvidia-smi" <<'EOF'
#!/usr/bin/env bash
echo 'Fixture GPU · CUDA Version 12'
EOF
cat > "$root/nvcc" <<'EOF'
#!/usr/bin/env bash
echo 'CUDA toolkit 12.0'
EOF
cat > "$root/dotnet" <<'EOF'
#!/usr/bin/env bash
case "$1" in
    --list-runtimes) echo runtime-11 ;;
    --list-sdks) echo sdk-11 ;;
    *) exit 1 ;;
esac
EOF
chmod +x "$root/"*
run() {
    { printf '%s\n' 'flags=(--user)' 'unit=fixture.service' 'start=500' 'end=700'; cat "$script"; } | job="$1" bash
}
run Logs > "$root/log"
grep -q app-log "$root/log"
grep -q system-log "$root/log"
grep -q 'Fixture GPU' "$root/log"
test "$(wc -c < "$root/log")" -lt 105000
if fixtureExit=1 run Logs > "$root/fail"; then exit 1; fi
run ServiceStatus > "$root/service"
grep -q '^active$' "$root/service"
run Dotnet > "$root/dotnet-output"
grep -q sdk-11 "$root/dotnet-output"
grep -q runtime-11 "$root/dotnet-output"
run Gpu > "$root/gpu"
grep -q 'CUDA toolkit' "$root/gpu"
echo 'OK scoped, bounded journal collection, access error, user service, .NET and GPU fixtures'
