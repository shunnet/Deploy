set -eu
case "$(uname -m)" in
    x86_64) arch=x64 ;;
    aarch64|arm64) arch=arm64 ;;
    *) echo "Unsupported CPU: $(uname -m)" >&2; exit 1 ;;
esac
command -v systemctl >/dev/null || { echo "systemctl missing: configure systemd before deployment" >&2; exit 1; }
python=ok
lock=ok
command -v python3 >/dev/null || python=missing
command -v flock >/dev/null || lock=missing
best=-
for runtime in "$(command -v dotnet || true)" /usr/share/dotnet/dotnet /usr/local/share/dotnet/dotnet /usr/lib/dotnet/dotnet /opt/dotnet/dotnet "$HOME/.dotnet/dotnet" /snap/bin/dotnet; do
    [ -x "$runtime" ] || continue
    versions=$("$runtime" --list-runtimes 2>/dev/null) || continue
    grep -q "^Microsoft.NETCore.App $net\\.0\\." <<< "$versions" || continue
    best="$runtime"
    if grep -q "^Microsoft.AspNetCore.App $net\\.0\\." <<< "$versions"; then
        echo "$arch $runtime web $python $lock"
        exit 0
    fi
done
echo "$arch $best core $python $lock"
