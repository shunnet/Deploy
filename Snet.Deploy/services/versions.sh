set -e
if [ ! -d "$base" ]; then
    printf '%s\n' - - - -
    exit 0
fi
cd -- "$base"
for slot in current previous; do
    link=$(readlink -- "$slot" || true)
    version=
    if [ -n "$link" ] && [ -f "$slot/.snet-version" ]; then
        version=$(head -c 256 "$slot/.snet-version" | head -n 1)
    fi
    printf '%s\n%s\n' "$link" "$version" | sed 's/^$/-/'
done
