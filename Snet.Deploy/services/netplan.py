"""Ubuntu 远端固定 IPv4 事务。标准输出仅包含界面需要的字段，绝不转发 YAML 或命令报错。"""

import base64
import contextlib
import fnmatch
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import time


ETC = Path("/etc/netplan")
RUN = Path("/run/netplan")
LIB = Path("/lib/netplan")
STATE = Path("/var/lib/snet-deploy-network")
PENDING = Path("/run/snet-deploy-network.pending")
TIMEOUT = 120
SETTLE_SECONDS = 6
DEVICE = re.compile(r"[a-zA-Z0-9][a-zA-Z0-9_.-]{0,14}")


class Rejected(Exception):
    """只允许预定义错误码穿过 SSH 边界。"""


def require(condition, code="invalid_request"):
    """条件不满足时终止请求，不返回异常中的主机配置。"""
    if not condition:
        raise Rejected(code)


def run(args, error, timeout=12):
    """直接传递参数，不经 shell，屏蔽可能包含密码的诊断输出。"""
    try:
        result = subprocess.run(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                stderr=subprocess.DEVNULL, timeout=timeout, check=False)
    except (OSError, subprocess.TimeoutExpired):
        raise Rejected(error)
    if result.returncode == 1 and args[:2] == ["arping", "-D"]:
        raise Rejected("duplicate")
    require(result.returncode == 0, error)
    return result.stdout


def links(timeout=12):
    """重新读取内核网络接口状态，拒绝由客户端代填地址或连接标记。"""
    values = json.loads(run(["ip", "-j", "addr", "show"], "read_failed", timeout=timeout))
    return {row["ifname"]: row for row in values}


def runtime(row, leases_only=False):
    """取得可用 CIDR，或仅返回可在重新取租后变化的动态 IPv4 地址。"""
    return {str(ipaddress.ip_interface(f"{a['local']}/{a['prefixlen']}"))
            for a in row.get("addr_info", []) if a.get("family") in ("inet", "inet6")
            and not a.get("tentative") and not a.get("dadfailed") and a.get("valid_life_time") != 0
            and (not leases_only or a["family"] == "inet" and not a.get("deprecated")
                 and (a.get("dynamic") or a.get("protocol") == "dhcp" or a.get("proto") == "dhcp")
                 and not ipaddress.ip_address(a["local"]).is_link_local)}


def trusted(info):
    """要求 root 所有，组及其他用户均不可写入。"""
    return info.st_uid == 0 and not info.st_mode & 0o022


def read_files():
    """按 Netplan 优先级收集快照。仅处理 root 管理的普通文件。"""
    files = {}
    for folder in (LIB, ETC, RUN):
        require(not folder.is_symlink() and (not folder.exists() or trusted(folder.stat())), "invalid_config")
        for path in sorted(folder.glob("*.yaml")):
            info = path.lstat()
            require(stat.S_ISREG(info.st_mode) and trusted(info)
                    and info.st_size <= 2**20, "invalid_config")
            files[path] = path.read_bytes()
    return files


def revision(files, rows=None):
    """读取基线同时记录硬件标识，避免同名网卡被替换后误改另一设备。"""
    digest = hashlib.sha256()
    for path, data in sorted(files.items()):
        digest.update(bytes(path) + b"\0" + hashlib.sha256(data).digest())
    if rows is not None:
        for name, row in sorted(rows.items()):
            if physical(name, row):
                digest.update((name + ":" + row.get("address", "") + "\n").encode())
    return digest.hexdigest()


def parse(data):
    """按标量原文解析，保留 YAML 行列位置，拒绝别名、重复键等歧义输入。"""
    try:
        import yaml
    except ImportError:
        raise Rejected("missing_yaml")

    def values(node):
        if isinstance(node, yaml.ScalarNode):
            return node.value
        if isinstance(node, yaml.SequenceNode):
            return [values(child) for child in node.value]
        result = {}
        for key, child in node.value:
            require(isinstance(key, yaml.ScalarNode) and key.value not in result, "invalid_config")
            result[key.value] = values(child)
        return result

    try:
        require(not any(isinstance(token, (yaml.tokens.AliasToken, yaml.tokens.AnchorToken, yaml.tokens.TagToken))
                        for token in yaml.scan(data)), "invalid_config")
        root = yaml.compose(data, Loader=yaml.BaseLoader)
        if root is None:
            return {}, None
        network = values(root)["network"]
        require(isinstance(network, dict), "invalid_config")
        return network, root
    except (KeyError, TypeError, ValueError, yaml.YAMLError):
        raise Rejected("invalid_config")


def definitions(files):
    """先按文件名遮盖，再按字典序合并。保存每个定义的来源以防误写。"""
    effective = {path.name: (path, data) for path, data in files.items()}
    devices = {}
    for _, (path, data) in sorted(effective.items()):
        network, _ = parse(data)
        for kind in ("ethernets", "wifis", "bridges", "bonds", "vlans", "vrfs", "tunnels",
                     "dummy-devices", "virtual-ethernets", "modems"):
            for key, props in (network.get(kind) or {}).items():
                if props == "":
                    props = {}
                require(isinstance(props, dict), "invalid_config")
                fields, sources = devices.setdefault((kind, key), ({}, {}))
                sources[path] = props
                for name, value in props.items():
                    if isinstance(value, list):
                        fields.setdefault(name, []).extend(value)
                    elif isinstance(value, dict):
                        fields.setdefault(name, {}).update(value)
                    else:
                        fields[name] = value
    return devices


def matches(name, row, key, fields):
    """保守匹配原名、重命名、MAC 和通配网卡。未解析的通配规则不会取得写权限。"""
    match = fields.get("match")
    if match is None:
        return name == key
    if match.get("macaddress", "").lower() not in ("", row.get("address", "").lower()):
        return False
    return fields.get("set-name") == name or fnmatch.fnmatchcase(name, match.get("name", "*"))


def physical(name, row):
    """限定可写对象为未加入桥或绑定组的物理以太网、无线网卡。"""
    return (DEVICE.fullmatch(name) and row.get("link_type") == "ether" and not row.get("master")
            and (Path("/sys/class/net") / name / "device").exists())


def addresses(fields):
    """读取普通 CIDR 与携带生命周期等扩展选项的地址。"""
    return [str(ipaddress.ip_interface(next(iter(a)) if isinstance(a, dict) else a))
            for a in fields.get("addresses", [])]


def describe(name, row, devices, pending=False):
    """返回脱敏的设备属性和内部编辑定位信息。复杂或外部托管的定义只读。"""
    candidates = [(k, value) for k, value in devices.items() if matches(name, row, k[1], value[0])]
    (kind, key), (fields, sources) = candidates[0] if len(candidates) == 1 else (
        ("ethernets", name), ({}, {}))
    reason = ""
    match = fields.get("match", {})
    overlay = ETC / ("99-snet-" + name + ".yaml")
    clouds = [p for p in sources if "cloud-init" in p.name and p.parent == ETC]
    protected = [a for path in clouds for a in addresses(sources[path])]
    source = overlay if clouds or not sources else next(iter(sources))
    if pending:
        reason = "pending"
    elif kind not in ("ethernets", "wifis") or not physical(name, row):
        reason = "virtual"
    elif len(candidates) > 1 or "driver" in match or (match != {} and not match.get("macaddress") and
                                match.get("name") != name) or ("match" in fields and not match):
        reason = "ambiguous"
    elif not sources and (any(not ipaddress.ip_interface(a).ip.is_link_local for a in runtime(row))
                          or (Path("/sys/class/net") / name / "wireless").exists()
                          or (kind, key) in devices):
        reason = "unmanaged"
    elif (len(clouds) > 1 or len(sources) > 1 and set(sources) != {overlay, *clouds}
          or any(p.parent != ETC for p in sources)
          or clouds and (clouds[0].name >= overlay.name or set(sources.get(overlay, {})) - {"addresses"})
          or source not in sources and source.exists()
          or any(isinstance(a, dict) for a in fields.get("addresses", []))
          or "openvswitch" in fields or fields.get("activation-mode") == "off"):
        reason = "managed"
    gateway = fields.get("gateway4") or next((r["via"] for r in fields.get("routes", [])
        if r.get("to") in ("default", "0.0.0.0/0") and "." in r.get("via", "")), "")
    dhcp = fields.get("dhcp4", "false").lower() in ("true", "yes", "on", "1") if sources else None
    info = dict(editable=not reason, reason=reason, dhcp4=dhcp, addresses=addresses(fields), protectedAddresses=protected,
                gateway=gateway, dns=fields.get("nameservers", {}).get("addresses", []))
    return info, (kind, key, source)


def patch(data, kind, key, wanted):
    """只替换目标 addresses 节点，避免重新序列化相邻接口、密码、DHCP 和路由。"""
    if data is None:
        return (f"network:\n  version: 2\n  {kind}:\n    {json.dumps(key)}:\n"
                f"      addresses: {json.dumps(wanted)}\n").encode()
    text = data.decode("utf-8")
    _, node = parse(text)
    for name in ("network", kind, key):
        node = next(v for k, v in node.value if k.value == name)
    original = next((v for k, v in node.value if k.value == "addresses"), None)
    replacement = json.dumps(wanted)
    if not hasattr(node, "flow_style"):
        start = end = node.start_mark.index
        replacement = " {addresses: " + replacement + "}"
    elif original is None:
        start = end = node.start_mark.index
        replacement = "addresses: " + replacement
        if node.flow_style:
            start = end = start + 1
            replacement += ", " if node.value else ""
        else:
            replacement += "\n" + " " * node.start_mark.column
    else:
        start, end = original.start_mark.index, original.end_mark.index
        if not original.flow_style:
            end = original.value[-1].end_mark.index
    result = (text[:start] + replacement + text[end:]).encode()
    before, _ = parse(data)
    if before[kind][key] == "":
        before[kind][key] = {}
    before[kind][key]["addresses"] = wanted
    require(parse(result)[0] == before, "invalid_config")
    return result


def validate_request(request):
    """严格限定接口、事务编号和完整 CIDR 格式，输入不参与路径拼接。"""
    require(isinstance(request, dict) and set(request) == {"device", "revision", "old", "new", "id"}
            and all(isinstance(v, str) for v in request.values()))
    require(DEVICE.fullmatch(request["device"]) and re.fullmatch("[0-9a-f]{32}", request["id"])
            and re.fullmatch("[0-9a-f]{64}", request["revision"]) and request["old"] != request["new"])
    for address in (request["old"], request["new"]):
        if not address:
            continue
        try:
            ip = ipaddress.IPv4Interface(address)
        except ValueError:
            raise Rejected("invalid_address")
        require(str(ip) == address and ip.network.prefixlen > 0 and 0 < ip.ip.packed[0] < 224
                and not ip.ip.is_loopback and not ip.ip.is_link_local and (ip.network.prefixlen >= 31 or
                ip.ip not in (ip.network.network_address, ip.network.broadcast_address)), "invalid_address")


def ssh_address(connection, rows):
    """保护当前 SSH 服务端的实际地址，包括 IPv4 映射地址。"""
    try:
        src, src_port, dest, dest_port = connection.split()
        ipaddress.ip_address(src)
        ip = ipaddress.ip_address(dest.split("%")[0])
        address = str(getattr(ip, "ipv4_mapped", None) or ip)
        require(0 < int(src_port) <= 65535 and 0 < int(dest_port) <= 65535, "ssh_protected")
        require(any(address == a.partition("/")[0] for row in rows.values() for a in runtime(row)),
                "ssh_protected")
        return address
    except ValueError:
        raise Rejected("ssh_protected")


def check_conflict(request, rows, devices):
    """拒绝本机重复地址，并只针对待添加地址执行一次链路层重复检测。"""
    old, new = (request[key].partition("/")[0] for key in ("old", "new"))
    if not new:
        return
    name = request["device"]
    for (_, key), (fields, _) in devices.items():
        for address in addresses(fields):
            if address.partition("/")[0] == new:
                require(address == request["old"] and matches(name, rows[name], key, fields), "duplicate")
        require(new != fields.get("gateway4")
                and not any(route.get("via") == new for route in fields.get("routes", [])), "invalid_address")
    for device, row in rows.items():
        for addr in row.get("addr_info", []):
            if addr["local"] == new:
                require(device == name and f"{new}/{addr['prefixlen']}" == request["old"], "duplicate")
    routes = json.loads(run(["ip", "-j", "-4", "route", "show", "table", "all"], "read_failed"))
    require(not any(route.get("gateway") == new for route in routes), "invalid_address")
    if old == new:
        return
    require(shutil.which("arping"), "missing_arping")
    require("LOWER_UP" in rows[name].get("flags", []), "arp_unavailable")
    # 只有 iputils 的 -D 语义明确表示未收到应答时成功。
    require(b"iputils" in run(["arping", "-V"], "arp_unavailable").lower(), "arp_unavailable")
    run(["arping", "-D", "-I", name, "-c", "3", "-w", "5", new], "arp_unavailable")


def secure_directory(folder):
    """拒绝软链接、非 root 管理和可被其他账户修改的目录。"""
    folder.mkdir(mode=0o700, exist_ok=True)
    info = folder.lstat()
    require(stat.S_ISDIR(info.st_mode) and trusted(info), "permission")


@contextlib.contextmanager
def lock(wait):
    """将应用、确认及独立定时恢复串行化，恢复任务必须等待当前写入结束。"""
    import fcntl
    secure_directory(STATE)
    with (STATE / "lock").open("a") as handle:
        try:
            fcntl.flock(handle, fcntl.LOCK_EX | (0 if wait else fcntl.LOCK_NB))
        except BlockingIOError:
            raise Rejected("busy")
        yield


def write(path, data):
    """同目录原子替换，配置、备份和事务日志均限制为 root 可读写。"""
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as handle:
        temp = Path(handle.name)
        try:
            handle.write(data)
            handle.flush()
            os.fsync(handle.fileno())
        except Exception:
            handle.close()
            temp.unlink(missing_ok=True)
            raise
    try:
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)


def pending_id():
    """以唯一标识防止旧定时器撤销之后的新事务。"""
    return PENDING.read_text() if PENDING.exists() else ""


def generate(files):
    """先在隔离根目录验证完整持久配置，拒绝仅在当前运行时才可生成的配置。"""
    with tempfile.TemporaryDirectory(dir=STATE) as folder:
        for path, data in files.items():
            if path.parent != RUN:
                dest = Path(folder) / ("etc" if path.parent == ETC else "lib") / "netplan" / path.name
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(data)
        run(["netplan", "generate", "--root-dir", folder], "generate_failed")


def rollback(folder, state):
    """不依赖 YAML 解析，撤下自己的 /run 覆盖和确认中断时写入的持久配置。"""
    try:
        name = state["file"]
        trial, dest = RUN / name, ETC / name
        candidate = (folder / "candidate").read_bytes()
        if trial.exists():
            require(not trial.is_symlink() and trial.read_bytes() == candidate, "rollback_failed")
            trial.unlink()
        backup = folder / "original"
        if dest.exists() and not dest.is_symlink() and dest.read_bytes() == candidate:
            if backup.exists():
                write(dest, backup.read_bytes())
            else:
                dest.unlink()
        run(["netplan", "apply"], "rollback_failed", timeout=40)
        write(folder / "reverted", b"")
        PENDING.unlink()
    except OSError:
        raise Rejected("rollback_failed")


def ready(state, connection, ready_by):
    """限时等待接口、固定地址和 DHCP 租约恢复，目标网卡的硬件标识不可变化。"""
    request = state["request"]
    name = request["device"]
    while True:
        require(time.monotonic() < state["deadline"], "expired")
        rows = links(timeout=2)
        if name in rows:
            row = rows[name]
            require(row.get("address") == state["mac"], "verify_failed")
            actual, leases = runtime(row), runtime(row, True)
            if (set(state["kept"]).issubset(actual) and len(leases) >= state["leases"]
                    and (not request["new"] or request["new"] in actual - leases)
                    and request["old"] not in actual):
                require(connection != state["connection"] and ssh_address(connection, rows)
                        == ssh_address(state["connection"], rows), "ssh_protected")
                return row
        remaining = ready_by - time.monotonic()
        require(remaining > 0, "verify_failed")
        time.sleep(min(0.25, remaining))


def verify(state, persistent, connection, ready_by):
    """等到运行态就绪后重新核验完整快照，避免等待期间有其他进程改写配置。"""
    row = ready(state, connection, ready_by)
    files = read_files()
    name = state["request"]["device"]
    require(revision(files) == state["final" if persistent else "trial"], "stale")
    info, _ = describe(name, row, definitions(files))
    require(info["addresses"] == state["wanted"], "verify_failed")
    require(time.monotonic() < state["deadline"], "expired")


def stage(request, connection, folder, encoded):
    """先备份及建立主机定时器，再试运行 /run 同名覆盖，未确认时绝不直接修改 /etc。"""
    require(not pending_id(), "busy")
    require(not folder.exists(), "expired")
    files, rows = read_files(), links()
    name = request["device"]
    require(revision(files, rows) == request["revision"] and name in rows, "stale")
    local = ssh_address(connection, rows)
    old, new = request["old"], request["new"]
    require(local not in (old.partition("/")[0], new.partition("/")[0]), "ssh_protected")
    devices = definitions(files)
    info, (kind, key, path) = describe(name, rows[name], devices)
    require(info["editable"] and path.parent == ETC and old not in info["protectedAddresses"], "read_only")
    active, leases = runtime(rows[name]), runtime(rows[name], True)
    require(old not in leases, "read_only")
    require(not old or old in info["addresses"], "stale")
    wanted = list(info["addresses"])
    if old and new:
        wanted[wanted.index(old)] = new
    elif old:
        wanted.remove(old)
    else:
        wanted.append(new)
    trial = RUN / path.name
    require(trial not in files and not (path not in files and LIB / path.name in files), "read_only")
    # cloud-init 可能在重启时重新生成原配置。独立片段仅保存用户追加的地址。
    candidate = patch(files.get(path), kind, key, wanted[len(info["protectedAddresses"]):])
    final = {**files, path: candidate}
    generate(final)
    check_conflict(request, rows, devices)
    secure_directory(RUN)
    secure_directory(ETC)
    folder.mkdir(mode=0o700)
    if path in files:
        write(folder / "original", files[path])
    for source in devices.get((kind, key), ({}, {}))[1]:
        if source != path:
            write(folder / ("base-" + source.name), files[source])
    write(folder / "candidate", candidate)
    write(folder / "restore.py", SNET_SOURCE)
    state = dict(request=request, connection=connection, file=path.name, mac=rows[name].get("address"),
                 kept=sorted(active - leases - {old}), leases=len(leases),
                 wanted=wanted, trial=revision({**files, trial: candidate}), final=revision(final),
                 deadline=time.monotonic() + TIMEOUT)
    write(folder / "state.json", json.dumps(state).encode())
    run(["systemd-run", "--quiet", "--unit=snet-ip-" + request["id"], "--collect",
         "--property=Restart=on-failure", "--property=RestartSec=10s",
         f"--on-active={TIMEOUT}s", "--timer-property=AccuracySec=1s", "/usr/bin/python3", "-I",
         str(folder / "restore.py"), "rollback", encoded, "timer"], "timer_failed")
    current = links()
    require(revision(read_files(), current) == request["revision"] and name in current
            and runtime(current[name]) == active and runtime(current[name], True) == leases, "stale")
    write(PENDING, request["id"].encode())
    try:
        write(trial, candidate)
        run(["netplan", "apply"], "apply_failed", timeout=40)
    except Exception:
        rollback(folder, state)
        raise


def finish(request, action, connection, folder):
    """新 SSH 连接校验试运行结果并提交；失败、撤销和超时使用同一回滚路径。"""
    if action == "rollback" and (folder / "reverted").exists() and pending_id() != request["id"]:
        return
    require(pending_id() == request["id"], "expired")
    state = json.loads((folder / "state.json").read_text())
    require(request == state["request"])
    if action == "rollback":
        try:
            rollback(folder, state)
        except Rejected:
            # SSH 失败仍可由计时器接手。计时器最多额外重试一分钟，避免持续应用网络配置。
            if connection == "timer" and time.monotonic() < state["deadline"] + 60:
                sys.exit(1)
            raise
        return
    try:
        ready_by = min(state["deadline"], time.monotonic() + SETTLE_SECONDS)
        verify(state, False, connection, ready_by)
        write(ETC / state["file"], (folder / "candidate").read_bytes())
        (RUN / state["file"]).unlink()
        verify(state, True, connection, ready_by)
        PENDING.unlink()
    except Exception:
        rollback(folder, state)
        return "reverted"
    # 即便停止计时器失败，pending 已撤销，迟到的回调也不能影响已确认的配置。
    with contextlib.suppress(Rejected):
        run(["systemctl", "stop", "snet-ip-" + request["id"] + ".timer"], "timer_failed", 5)


def handle(action, encoded, connection):
    """按单一请求处理读取或事务指令。回滚必须能在 PyYAML 缺失时独立执行。"""
    require(os.geteuid() == 0, "permission")
    if action != "rollback":
        require(shutil.which("netplan"), "missing_netplan")
    if action == "read":
        files = read_files()
        devices = definitions(files)
        pending = bool(pending_id())
        rows = links()
        return dict(revision=revision(files, rows), interfaces={
            name: describe(name, row, devices, pending)[0] for name, row in rows.items()
        })
    require(action in ("apply", "rollback", "confirm"))
    request = json.loads(base64.b64decode(encoded, validate=True))
    validate_request(request)
    folder = STATE / request["id"]
    with lock(action == "rollback"):
        if action == "apply":
            stage(request, connection, folder, encoded)
        elif finish(request, action, connection, folder):
            return {"error": "reverted", "backup": str(folder)}
    return {"backup": str(folder)}


if __name__ == "__main__":
    os.umask(0o077)
    os.environ.clear()
    os.environ.update(PATH="/usr/sbin:/usr/bin:/sbin:/bin", LC_ALL="C.UTF-8")
    try:
        result = handle(*sys.argv[1:])
    except Rejected as error:
        result = {"error": str(error)}
    except Exception:
        result = {"error": "read_failed" if sys.argv[1:2] == ["read"] else "write_failed"}
    print(json.dumps(result, separators=(",", ":")))
