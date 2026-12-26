set -euo pipefail
[ "$(realpath -m -- "$base")" = "$base" ] || exit 1
if [ ! -d "$base" ]; then
    printf '%s\n' - - - -
    exit 0
fi
cd -- "$base"
if [ -e .snet-lock ]; then
    [ -f .snet-lock ] && [ ! -L .snet-lock ] || exit 1
    exec 9<.snet-lock
    flock -s -w 5 9 || { echo "Deployment is busy" >&2; exit 1; }
fi
for slot in current previous; do
    link=$(readlink -- "$slot" || true)
    version=
    if [ -n "$link" ]; then
        [[ "$link" =~ ^releases/[0-9a-f]{32}$ ]] && [ -d "$link" ] &&
            [ ! -L releases ] && [ ! -L "$link" ] && [ ! -L "$link/.snet-version" ] || exit 1
        if [ -f "$link/.snet-version" ]; then
            version=$(head -c 256 "$link/.snet-version" | head -n 1)
        fi
    fi
    printf '%s\n%s\n' "$link" "$version" | sed 's/^$/-/'
done
