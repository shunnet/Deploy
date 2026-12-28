set -eu
# 只接收程序生成的 Base64 路径和两个固定标志；不允许解释用户输入的 shell 内容。
exec python3 -I - "$encoded_path" "$expected_type" "$recursive" <<'PY'
import base64
import errno
import os
import shutil
import stat
import sys

path = base64.b64decode(sys.argv[1], validate=True)
parts = path.split(b"/")
if len(parts) < 3 or parts[0] or any(p in (b"", b".", b"..") for p in parts[1:]):
    sys.exit("Invalid absolute path")
name = parts[-1]
# 按目录句柄逐层打开父路径，避免 SFTP 检查后父目录被替换成符号链接。
flags = os.O_DIRECTORY | os.O_NOFOLLOW | os.O_PATH
parent = os.open(b"/", flags)
try:
    for part in parts[1:-1]:
        child = os.open(part, flags, dir_fd=parent)
        os.close(parent)
        parent = child
    os.fchdir(parent)
finally:
    os.close(parent)

try:
    mode = os.lstat(name).st_mode
    if sys.argv[2] == "file" and stat.S_ISREG(mode):
        os.unlink(name)
    elif sys.argv[2] == "folder" and stat.S_ISDIR(mode):
        if sys.argv[3] == "0":
            os.rmdir(name)
        elif sys.argv[3] == "1" and shutil.rmtree.avoids_symlink_attacks:
            # 跨越挂载点可能波及其他磁盘，发现选中目录内挂载了文件系统就停止。
            mount_path = path.replace(b"\\", b"\\134").replace(b" ", b"\\040")
            with open("/proc/self/mountinfo", "rb") as mounts:
                for line in mounts:
                    mount = line.split()[4]
                    if mount == mount_path or mount.startswith(mount_path + b"/"):
                        sys.exit("Cannot delete a mounted filesystem")
            shutil.rmtree(name)
        else:
            sys.exit("Safe recursive deletion is unavailable")
    else:
        sys.exit("File type changed or unsupported")
except OSError as error:
    if sys.argv[3] == "0" and error.errno == errno.ENOTEMPTY:
        print("SNET_DIRECTORY_NOT_EMPTY")
        sys.exit(0)
    sys.exit(str(error))
PY
