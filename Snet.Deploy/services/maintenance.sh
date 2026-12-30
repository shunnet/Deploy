set -euo pipefail
export LC_ALL=C
export PATH="$PATH:/usr/share/dotnet:/usr/local/share/dotnet:$HOME/.dotnet:/usr/lib/wsl/lib"
system_info() {
    uname -srmo
    grep '^PRETTY_NAME=' /etc/os-release || true
    uptime
    lscpu | grep -E '^(Architecture|CPU\(s\)|Model name|Socket\(s\)):' || true
    free -h
}
gpu_info() {
    command -v nvidia-smi >/dev/null || { echo 'nvidia-smi unavailable'; return 1; }
    timeout 8 nvidia-smi --query-gpu=name,driver_version,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv || return 1
    timeout 8 nvidia-smi | grep 'CUDA Version' || true
    if command -v nvcc >/dev/null; then nvcc --version; else echo 'nvcc unavailable'; fi
}
case "$job" in
    SystemInfo) system_info ;;
    Dotnet)
        command -v dotnet || { echo '.NET unavailable'; exit 1; }
        dotnet --list-sdks
        dotnet --list-runtimes ;;
    Gpu) gpu_info ;;
    Disk)
        lsblk -o NAME,MODEL,TYPE,SIZE,ROTA,FSTYPE,MOUNTPOINTS
        timeout 10 df -lhT -x tmpfs -x devtmpfs
        if command -v smartctl >/dev/null; then
            while read -r device kind; do
                [ "$kind" = disk ] || continue
                timeout 5 smartctl -H "$device" || echo "$device: SMART unavailable or unhealthy"
            done < <(lsblk -dnpo NAME,TYPE)
        else echo 'smartctl unavailable'; fi ;;
    ServiceStatus)
        systemctl "${flags[@]}" show -p LoadState -p ActiveState -p SubState -p MainPID -p NRestarts -p Result "$unit"
        systemctl "${flags[@]}" is-active "$unit" ;;
    Logs)
        echo '--- System ---'
        system_info
        echo '--- GPU ---'
        gpu_info || true
        echo '--- Service ---'
        systemctl "${flags[@]}" show -p ActiveState -p SubState -p MainPID -p Result "$unit" || true
        error=0
        logs() {
            journalctl --no-pager -o short-iso --since "@$start" --until "@$end" "$@" 2>&1 | tail -c 98304 || error=1
        }
        echo '--- Application ---'
        logs "${flags[@]}" -u "$unit" -n 500
        echo '--- System journal ---'
        logs -n 500
        exit "$error" ;;
    *) exit 2 ;;
esac
