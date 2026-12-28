set -eu
. /etc/os-release
[ "$ID" = ubuntu ] || { echo "Ubuntu required" >&2; exit 1; }
export LC_ALL=C
read -ra dependencies <<< "$requested"
channel=
packages=()
for item in "${dependencies[@]}"; do
    case "$item" in
        dotnet-sdk-*) channel=${item#dotnet-sdk-} ;;
        python3|util-linux) packages+=("$item") ;;
        *) exit 1 ;;
    esac
done
if [[ -n "$channel" ]]; then
    [[ "$channel" =~ ^[0-9]+\.0$ ]] || exit 1
    command -v curl >/dev/null || packages+=(curl)
fi
if (( ${#packages[@]} )); then
    printf 'SNET_INSTALL:apt-update\n'
    elevate apt-get update -qq
    printf '\nSNET_INSTALL:apt-install\n'
    elevate env DEBIAN_FRONTEND=noninteractive apt-get -y --no-remove install "${packages[@]}"
fi
if [[ -n "$channel" ]]; then
    work=$(mktemp -d)
    trap 'rm -f -- "$work/dotnet-install.sh"; rmdir -- "$work"' EXIT
    cd "$work"
    printf '\nSNET_INSTALL:script\n'
    curl --proto '=https' --proto-redir '=https' -fsSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
    chmod 700 dotnet-install.sh
    printf '\nSNET_INSTALL:sdk\n'
    elevate ./dotnet-install.sh --version latest --install-dir /usr/share/dotnet --channel "$channel"
fi
printf '\nSNET_INSTALL:done\n'
