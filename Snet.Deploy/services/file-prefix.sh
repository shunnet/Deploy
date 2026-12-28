set -eu
# 用已核验的 SSH 登录账户只读计算前缀，不把大文件的已传内容再次发回本机。
exec python3 -I -S - "$encoded_path" "$length" <<'PY'
import base64
import hashlib
import os
import stat
import sys

parts = base64.b64decode(sys.argv[1], validate=True).split(b"/")
remaining = int(sys.argv[2])
if parts[0] or remaining < 0 or any(p in (b"", b".", b"..") for p in parts[1:]):
    sys.exit(1)
flags = os.O_DIRECTORY | os.O_NOFOLLOW | os.O_PATH
parent = os.open("/", flags)
try:
    for part in parts[1:-1]:
        child = os.open(part, flags, dir_fd=parent)
        os.close(parent)
        parent = child
    fd = os.open(parts[-1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
finally:
    os.close(parent)

digest = hashlib.sha256()
with os.fdopen(fd, "rb") as stream:
    if not stat.S_ISREG(os.fstat(fd).st_mode):
        sys.exit(1)
    while remaining:
        data = stream.read(min(remaining, 1 << 20))
        if not data:
            sys.exit(1)
        digest.update(data)
        remaining -= len(data)
print(digest.hexdigest())
PY
