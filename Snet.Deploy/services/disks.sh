# A read-only inventory. Do not install utilities, request sudo or wake sleeping disks for SMART.
set -e
export PATH=/usr/sbin:/usr/bin:/sbin:/bin LC_ALL=C.UTF-8
fields='NAME,KNAME,PATH,MAJ:MIN,SIZE,TYPE,FSTYPE,ROTA,RO,TRAN,UUID,MODEL,FSSIZE,FSAVAIL,FSUSED,'
if ! command -v python3 >/dev/null; then
    exec lsblk -b -J -o "${fields}MOUNTPOINT"
fi
python3 -I - "$fields" <<'PY'
import concurrent.futures
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time


def inventory():
    """Older Ubuntu releases expose only the singular MOUNTPOINT column."""
    for suffix in ('MOUNTPOINTS', 'MOUNTPOINT'):
        result = subprocess.run(['lsblk', '-b', '-J', '-o', sys.argv[1] + suffix],
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=8)
        if not result.returncode:
            return json.loads(result.stdout)
    sys.exit('lsblk inventory unavailable')


def mount_flags():
    """Read mount flags, including bind mounts, without traversing mount paths."""
    points = {}
    with open('/proc/self/mountinfo', encoding='utf-8', errors='replace') as stream:
        for line in stream:
            fields = line.split()
            path = re.sub(r'\\([0-7]{3})', lambda match: chr(int(match[1], 8)), fields[4])
            points[path] = 'ro' in fields[5].split(',')
    return points


def health(disk):
    """Limit SMART work independently from the main inventory; report only supported fields."""
    path = disk['path']
    if not re.fullmatch(r'/dev/[A-Za-z0-9_-]+', path) or path != '/dev/' + disk['kname']:
        return
    if path.startswith('/dev/nvme'):
        for sensor in Path('/sys/class/block', disk['kname'], 'device').glob('hwmon*/temp1_input'):
            try:
                disk['temperature'] = int(sensor.read_text()) / 1000
                break
            except (OSError, ValueError):
                pass
    remaining = deadline - time.monotonic()
    if not smart or remaining <= 0 or not os.access(path, os.R_OK):
        return
    try:
        result = subprocess.run([smart, '-j', '-n', 'standby', '-i', '-H', '-A', path],
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=min(2, remaining))
        info = json.loads(result.stdout)
        disk['rpm'] = info.get('rotation_rate')
        disk['temperature'] = info.get('temperature', {}).get('current', disk.get('temperature'))
        disk['healthy'] = info.get('smart_status', {}).get('passed')
        disk['hours'] = info.get('power_on_time', {}).get('hours')
    except (OSError, ValueError, AttributeError, subprocess.SubprocessError):
        pass


try:
    data = inventory()
    data['readOnlyMounts'] = [path for path, ro in mount_flags().items() if ro]
except (OSError, ValueError, subprocess.SubprocessError):
    sys.exit('Disk inventory unavailable')
smart = shutil.which('smartctl')
deadline = time.monotonic() + 4
drives = [d for d in data['blockdevices'] if d['type'] == 'disk' and d.get('path') and d.get('kname')]
with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
    list(pool.map(health, drives))
print(json.dumps(data, separators=(',', ':')))
PY
