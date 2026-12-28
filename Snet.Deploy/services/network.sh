# One read-only sample. Query only local kernel and resolver state, never remote hosts.
set -e
export PATH=/usr/sbin:/usr/bin:/sbin:/bin LC_ALL=C
python3 -I - <<'PY'
import ipaddress
import json
import os
from pathlib import Path
import re
import subprocess


def query(*args):
    try:
        result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                check=True, timeout=3, encoding='utf-8', errors='replace')
        return result.stdout
    except (OSError, subprocess.SubprocessError):
        return ''


def read(path):
    try:
        return path.read_text(encoding='ascii').strip()
    except (OSError, UnicodeError):
        return ''


def kind(name, path, link):
    if link.get('link_type') == 'loopback' or name == 'lo':
        return 'loopback'
    if (path / 'bridge').exists():
        return 'bridge'
    if (path / 'wireless').exists() or (path / 'phy80211').exists():
        return 'wifi'
    if (Path('/sys/devices/virtual/net') / name).exists():
        return 'virtual'
    return 'ethernet' if link.get('link_type') == 'ether' else 'other'


def add_dns(name, value):
    # Discard TLS names and scopes; no DNS lookup is performed.
    try:
        address = str(ipaddress.ip_address(value.split('#')[0].split('%')[0]))
        dns.setdefault(name, []).append(address)
    except ValueError:
        pass


raw = query('ip', '-j', 'address', 'show')
if not raw:
    raise SystemExit('Cannot read local network interfaces with iproute2')
links = json.loads(raw)
routes = {}
dhcp = set()
for family in ('-4', '-6'):
    defaults = json.loads(query('ip', '-j', family, 'route', 'show', 'default') or '[]')
    for entry in sorted(defaults, key=lambda route: route.get('metric', 0)):
        if entry.get('gateway') and entry.get('dev'):
            routes.setdefault(entry['dev'], entry['gateway'])
        if family == '-4' and entry.get('protocol') == 'dhcp':
            dhcp.add(entry.get('dev'))

# Query all interfaces in one request. A global resolver is not per-interface DNS.
dns = {}
for line in query('resolvectl', 'dns').splitlines():
    match = re.match(r'^Link \d+ \((.+)\):\s*(.*)$', line)
    if match:
        for value in match[2].split():
            add_dns(match[1], value)
if not dns:
    device = ''
    for line in query('nmcli', '-t', '-e', 'no', '-f', 'GENERAL.DEVICE,IP4.DNS,IP6.DNS', 'device', 'show').splitlines():
        key, _, value = line.partition(':')
        if key == 'GENERAL.DEVICE':
            device = value
        elif device and key.startswith(('IP4.DNS', 'IP6.DNS')):
            add_dns(device, value)

adapters = []
for link in links:
    name = link['ifname']
    path = Path('/sys/class/net') / name
    flags = link.get('flags', [])
    state = link.get('operstate')
    connected = state == 'UP' or (state == 'UNKNOWN' and 'UP' in flags and 'LOWER_UP' in flags)
    speed = read(path / 'speed') if connected else ''
    addresses = []
    for address in link.get('addr_info', []):
        if address.get('family') not in ('inet', 'inet6'):
            continue
        addresses.append(f"{address['local']}/{address['prefixlen']}")
        if address['family'] == 'inet' and (address.get('dynamic') or address.get('protocol') == 'dhcp'):
            dhcp.add(name)
    adapters.append(dict(name=name, kind=kind(name, path, link), connected=connected,
                         mac=link.get('address', ''), speedMbps=int(speed) if speed.isdigit() and int(speed) <= 2147483647 else 0,
                         dhcp4=True if name in dhcp else None, gateway=routes.get(name, ''),
                         dns=dns.get(name, []), addresses=addresses))
ssh = os.environ.get('SSH_CONNECTION', '').split()
print(json.dumps(dict(sshAddress=ssh[2] if len(ssh) == 4 else '', adapters=adapters,
                      bootId=read(Path('/proc/sys/kernel/random/boot_id'))), separators=(',', ':')))
PY
