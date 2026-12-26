#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
# Stub both commands so this check never contacts a GPU.
nvidia-smi() { return 99; }
timeout() { return 124; }
result=$(source Snet.Deploy/services/monitor.sh)
grep -qx 'gpu-error:124' <<<"$result"
timeout() { :; }
result=$(source Snet.Deploy/services/monitor.sh)
grep -qx 'gpu-error:empty' <<<"$result"
timeout() {
    [ "$3" = '--query-gpu=index,uuid,name,utilization.gpu,memory.used,memory.total,temperature.gpu' ] || return 2
    echo '0, GPU-12345678, Demo, 11, 1024, 4096, 42'
}
result=$(source Snet.Deploy/services/monitor.sh)
grep -qx '0, GPU-12345678, Demo, 11, 1024, 4096, 42' <<<"$result"
echo 'GPU script simulations passed'
result=$(source Snet.Deploy/services/snapshot.sh && source Snet.Deploy/services/monitor.sh)
test "$(wc -l <<<"$result")" -eq 11
grep -qx '0, GPU-12345678, Demo, 11, 1024, 4096, 42' <<<"$result"
echo 'System snapshot passed'
