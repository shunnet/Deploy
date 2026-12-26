set -e
cpu() { awk '/^cpu /{printf "%.0f %.0f\n",$2+$3+$4+$5+$6+$7+$8+$9,$5+$6;exit}' /proc/stat; }
read -r a b < <(cpu)
sleep 0.5
read -r c d < <(cpu)
awk -v a="$a" -v b="$b" -v c="$c" -v d="$d" '/MemTotal/{t=$2}/MemAvailable/{m=$2}END{if(c<=a||!t)exit 1;printf "%.1f %.1f %.1f\n",100*(1-(d-b)/(c-a)),100*(1-m/t),t/1048576}' /proc/meminfo
df -Pk / | awk 'NR==2{print $3,$2}'
gpu=$(command -v nvidia-smi || true)
if [ -z "$gpu" ]; then
    for candidate in /usr/bin/nvidia-smi /usr/local/bin/nvidia-smi /usr/lib/wsl/lib/nvidia-smi; do
        if [ -x "$candidate" ]; then gpu=$candidate; break; fi
    done
fi
if [ -z "$gpu" ]; then
    echo gpu-error:missing
elif data=$(timeout 5 "$gpu" --query-gpu=index,uuid,name,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv,noheader,nounits 2>/dev/null); then
    if [ -n "$data" ]; then printf '%s\n' "$data"; else echo gpu-error:empty; fi
else
    echo "gpu-error:$?"
fi
