set -euo pipefail
export LC_ALL=C
export PATH="$PATH:/usr/share/dotnet:/usr/local/share/dotnet:$HOME/.dotnet:/usr/lib/wsl/lib"
[ "$(id -un)" = "$user" ] && [ "$(realpath -m "$base")" = "$base" ] || exit 1

# Only emit booleans, counts and enumerated results. Do not return application
# configuration, logs, process arguments, OS environment or command stderr.
if timeout -k 1 4 "${runtime:-dotnet}" --list-runtimes 2>/dev/null |
    grep "^Microsoft.NETCore.App $net\.0\." >/dev/null; then
    echo runtime=ok
else
    echo runtime=missing
fi
if [ -d "$base" ] && [ -r "$base" ] && [ -w "$base" ] && [ -x "$base" ]; then
    echo access=ok
else
    echo access=denied
fi
if ! command -v nvidia-smi >/dev/null; then
    echo gpu=absent
elif timeout -k 1 3 nvidia-smi --query-gpu=index --format=csv,noheader 2>/dev/null | grep -E '^[0-9]+$' >/dev/null; then
    echo gpu=ok
else
    echo gpu=unknown
fi

# Inspect the deployment filesystem and the one configured port. The socket
# must belong to the exact managed PID reported by deploy.sh after ownership checks.
command -v python3 >/dev/null || exit 0
timeout -k 1 4 python3 - "$base" "$pid" "$port" <<'PY' || true
import os, pathlib, sys
base, pid, port = sys.argv[1:]
try:
    disk = os.statvfs(base)
    print("free=" + str(disk.f_bavail * disk.f_frsize // 1048576))
except OSError:
    print("free=unknown")

def listener():
    if port == '0' or pid == '0':
        return 'unknown'
    process = pathlib.Path('/proc') / pid
    owned = set()
    for item in (process / 'fd').iterdir():
        try:
            owned.add(os.readlink(item))
        except FileNotFoundError:
            continue
    result = 'closed'
    for name in ('tcp', 'tcp6'):
        table = process / 'net' / name
        if not table.exists():
            continue
        with table.open() as rows:
            next(rows, None)
            for row in rows:
                fields = row.split()
                if fields[3] != '0A' or int(fields[1].split(':')[-1], 16) != int(port):
                    continue
                if 'socket:[' + fields[9] + ']' in owned:
                    return 'owned'
                result = 'other'
    return result

try:
    print("port=" + listener())
except OSError:
    print("port=unknown")
PY
