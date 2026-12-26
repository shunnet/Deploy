# Host metadata only. The caller appends one monitor.sh sample in the same SSH command.
export LC_ALL=C
os=$(awk -F= '/^PRETTY_NAME=/{sub(/^[^=]*=/,"");gsub(/^"|"$/,"");print;exit}' /etc/os-release 2>/dev/null)
model=$(awk -F: '/^(model name|Hardware|Processor)[[:space:]]*:/{sub(/^[^:]*:[[:space:]]*/,"");print;exit}' /proc/cpuinfo)
cores=$(lscpu -p=socket,core 2>/dev/null | awk '!/^#/ && !seen[$0]++ {n++} END{if(n)print n}')
threads=$(getconf _NPROCESSORS_ONLN 2>/dev/null)
uptime_seconds=$(awk '{print int($1)}' /proc/uptime)
printf '%s\n' "$(uname -n)" "$os" "$(uname -r)" "$(uname -m)" "$model" "$cores" "$threads" "$uptime_seconds" | sed 's/^[[:space:]]*$/-/'
