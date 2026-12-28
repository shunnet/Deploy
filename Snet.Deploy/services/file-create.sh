set -eu
# elevate 使用标准输入传递一次 sudo 授权。目录参数独立传入，不作为命令解释。
[ "$(/usr/bin/id -un)" = "$deploy_user" ] || exit 1
elevate /usr/bin/python3 -I -S -c "$(cat <<'PY'
import base64
import os
import stat
import sys

path = base64.b64decode(sys.argv[1], validate=True)
parts = path.split(b"/")
if not path.startswith((b"/opt/", b"/srv/", b"/var/www/")) or any(
        part in (b"", b".", b"..") for part in parts[1:]):
    sys.exit("Invalid deployment directory")

uid = int(os.environ["SUDO_UID"])
gid = int(os.environ["SUDO_GID"])
if uid <= 0 or gid < 0:
    sys.exit("Invalid deployment account")

# 逐层检查已有父目录，不创建中间级别，也不允许替换或接管已有条目。
flags = os.O_DIRECTORY | os.O_NOFOLLOW | os.O_RDONLY
parent = os.open(b"/", flags)
try:
    for part in parts[1:-1]:
        child = os.open(part, flags, dir_fd=parent)
        os.close(parent)
        parent = child
        info = os.fstat(parent)
        if info.st_uid not in (0, uid) or info.st_mode & (stat.S_IWGRP | stat.S_IWOTH):
            sys.exit("Parent must be owned by root or the deployment account and not writable by other users")
    if info.st_uid != 0:
        sys.exit("Parent is not managed by root")
    name = parts[-1]
    os.umask(0o027)
    os.mkdir(name, 0o750, dir_fd=parent)
    try:
        created = os.open(name, flags, dir_fd=parent)
        try:
            os.fchown(created, uid, gid)
        finally:
            os.close(created)
    except OSError:
        os.rmdir(name, dir_fd=parent)
        raise
finally:
    os.close(parent)
print("SNET_DIRECTORY_CREATED")
PY
)" "$encoded_path"
