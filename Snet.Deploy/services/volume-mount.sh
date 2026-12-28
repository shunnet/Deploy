set -eu
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
# $@ 由 VolumeMount.Command 固定为六项。sudo 密码只经 elevate 的标准输入传递。
elevate /usr/bin/python3 -I -S -c "$(cat <<'PY'
import fcntl
import json
import os
import re
import stat
import subprocess
import sys


def require(condition, code="SNET_CHANGED"):
    """检查失败立即返回固定状态，不向用户暴露原始设备内容。"""
    if not condition:
        print(code)
        sys.exit(0)


def probe(*args):
    """只读设备检查，不向子进程转发 sudo 输入。"""
    return subprocess.check_output(args, stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                   timeout=8, text=True, errors="replace")


def walk(nodes):
    """遍历包括逻辑卷的设备树以识别克隆分区。"""
    for item in nodes:
        yield item
        yield from walk(item.get("children", []))


def protected_directory(path):
    """拒绝符号链接以及非 root 可修改的挂载目录。"""
    fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    info = os.fstat(fd)
    require(info.st_uid == 0 and not info.st_mode & 0o022, "SNET_DIRECTORY")
    return fd


def mounts():
    """读取本次挂载所处命名空间的实际挂载，包含 bind 挂载。"""
    with open("/proc/self/mountinfo", encoding="ascii", errors="replace") as table:
        return [line.split() for line in table]


def verify_disk():
    """拒绝系统盘、分层设备、交换分区、过期身份和重复 UUID。"""
    tree = json.loads(probe("/usr/bin/lsblk", "-bJ", "-o",
                            "NAME,TYPE,MAJ:MIN,SIZE,RO,UUID,FSTYPE,MOUNTPOINT"))["blockdevices"]
    matches = [item for item in walk(tree) if (item.get("uuid") or "").lower() == uuid]
    require(len(matches) == 1)
    part = matches[0]
    require(part["name"] == name and part["type"] == "part" and part["maj:min"] == dev_id and
            part["fstype"] == fs and int(part["size"]) == int(size))
    disk = next((d for d in tree if part in d.get("children", [])), None)
    require(disk and disk["type"] == "disk" and not disk["fstype"])
    family = [disk] + disk["children"]
    require(all(p["type"] == "part" and not p.get("children") for p in disk["children"]), "SNET_BUSY")
    require(all(not p["mountpoint"] and p["fstype"] != "swap" for p in family), "SNET_BUSY")
    require(mode == "ro" or all(p["ro"] in (False, 0, "0") for p in (disk, part)), "SNET_BUSY")
    require(all(not os.listdir("/sys/dev/block/" + p["maj:min"] + "/holders") for p in family), "SNET_BUSY")
    # 绕过 udev 缓存，重新读取分区签名并核对 UUID，不要求设备标签使用特定编码。
    values = dict(line.split("=", 1) for line in probe("/usr/sbin/blkid", "-p", "-o", "export",
                  "-s", "UUID", "-s", "TYPE", device).splitlines() if "=" in line)
    require(values["UUID"].lower() == uuid and values["TYPE"] == fs)
    current = os.stat(device, follow_symlinks=False)
    require(os.path.samestat(opened, current) and current.st_rdev == opened.st_rdev)
    numbers = {p["maj:min"] for p in family}
    require(not any(row[2] in numbers or row[4] == target for row in mounts()), "SNET_BUSY")


name, dev_id, uuid, fs, size, mode = sys.argv[1:]
require(re.fullmatch(r"(?:(?:sd|vd|xvd)[a-z]+|nvme[0-9]+n[0-9]+p|mmcblk[0-9]+p)[1-9][0-9]*", name))
require(re.fullmatch(r"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}", uuid) and uuid != "00000000-0000-0000-0000-000000000000")
require(fs in ("ext4", "xfs") and mode in ("ro", "rw") and int(size) > 0)
device, target = "/dev/" + name, "/mnt/snet-" + uuid
try:
    # /mnt 的文件描述符锁串行化各客户端的挂载，设备描述符固定本次检查对象。
    root = protected_directory("/mnt")
    fcntl.flock(root, fcntl.LOCK_EX | fcntl.LOCK_NB)
    source = os.open(device, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    opened = os.fstat(source)
    require(stat.S_ISBLK(opened.st_mode) and "%d:%d" % (os.major(opened.st_rdev), os.minor(opened.st_rdev)) == dev_id)
    verify_disk()
except BlockingIOError:
    require(False, "SNET_BUSY")
except (OSError, ValueError, KeyError, subprocess.SubprocessError):
    require(False)

created = False
try:
    try:
        os.mkdir(target, 0o755)
        created = True
    except FileExistsError:
        pass
    directory = protected_directory(target)
    require(not os.listdir(directory) and not os.path.ismount(target), "SNET_DIRECTORY")
except OSError:
    require(False, "SNET_DIRECTORY")

# 只读模式不重放文件系统日志。显式给出设备和目录，禁止外部 mount helper。
options = mode + ",nosuid,nodev,noexec"
if mode == "ro":
    options += ",noload" if fs == "ext4" else ",norecovery"
try:
    status = subprocess.run(["/usr/bin/mount", "-i", "-t", fs, "-o", options, device, target],
                            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                            timeout=15).returncode
    records = [row for row in mounts() if row[4] == target]
    if status and not records:
        if created and os.path.samestat(os.fstat(directory), os.stat(target, follow_symlinks=False)):
            os.rmdir(target)
        require(False, "SNET_FAILED")
    require(len(records) == 1 and records[0][2] == dev_id and
            {mode, "nosuid", "nodev", "noexec"} <= set(records[0][5].split(",")), "SNET_UNCERTAIN")
except (OSError, subprocess.SubprocessError):
    require(False, "SNET_UNCERTAIN")
print("SNET_MOUNTED")
PY
)" "$@"
