# SSH stdin carries only a single session credential. Never export or log it.
IFS= read -r snetPassword || exit 1
elevate() {
    if [ -z "$snetPassword" ]; then
        sudo -n "$@"
    else
        printf '%s\n' "$snetPassword" | sudo -k -S -p '' "$@"
    fi
}
