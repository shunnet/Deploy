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
        [[ "$link" =~ ^releases/[A-Za-z0-9][A-Za-z0-9_.+-]{0,95}$ ]] && [ -d "$link" ] &&
            [ ! -L releases ] && [ ! -L "$link" ] && [ ! -L "$link/.snet-version" ] &&
            { [ ! -e "$link/.snet-version" ] || [ -f "$link/.snet-version" ]; } || exit 1
        if [ -f "$link/.snet-version" ]; then
            version=$(head -c 256 "$link/.snet-version" | head -n 1)
        fi
        [[ "$link" =~ ^releases/[0-9a-f]{32}$ ]] || [ "$link" = "releases/$version" ] || exit 1
    fi
    printf '%s\n%s\n' "$link" "$version" | sed 's/^$/-/'
done
if [ -n "${digestEntry:-}" ]; then
    digest=-
    release=$(readlink -- current || true)
    if [ -n "$release" ] && [ -f "$release/$digestEntry" ] && [ ! -L "$release/$digestEntry" ]; then
        digest=$(sha256sum -- "$release/$digestEntry" | cut -d ' ' -f 1)
    fi
    printf '%s\n' "$digest"
fi
