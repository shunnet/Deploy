"""Ubuntu 离线解压回归。python3 -B tests/file_extract_test.py -v，不连接 SSH。"""

import base64
import bz2
import ctypes
import gzip
import io
import lzma
import os
from pathlib import Path
import stat
import subprocess
import sys
import tarfile
import tempfile
import unittest
import zipfile


SOURCE = Path(__file__).resolve().parents[1] / "Snet.Deploy" / "services" / "file-extract.sh"
DATA = b"Snet.Deploy\n"
# 本地生成的单文件样本，无需在测试机安装打包工具。RAR4/5 使用存储模式，
# 7z 使用 7-Zip 的 -mx0，Zstandard 使用 Python tarfile 和 libzstd。
SAMPLES = {
    "rar4.rar": "UmFyIRoHAM+QcwAADQAAAAAAAADIPHQAgCoADAAAAAwAAAADbx4TeQAAIVgUMAoApIEAAHNhbXBsZS50eHRTbmV0LkRlcGxveQoEsHsAAAcA",
    "rar5.rar": "UmFyIRoHAQDFGjMyAwEAAAR3xRgYAgIZBBmkgwKaepFIAAEJaGVsbG8udHh0U25ldC5EZXBsb3kgYXJjaGl2ZSB0ZXN0Ch13VlEDBQQA",
    "sample.7z": "N3q8ryccAARrGN8sDAAAAAAAAABCAAAAAAAAAJqmvcZTbmV0LkRlcGxveQoBBAYAAQkMAAcLAQABAQAMDAAICgFvHhN5AAAFAREXAHMAYQBtAHAAbABlAC4AdAB4AHQAAAAZABUGAQAgAAAAAAA=",
    "sample.txt.zst": "KLUv/SAMYQAAU25ldC5EZXBsb3kK",
    "sample.tar.zst": "KLUv/WAAJ50CAHQDc2FtcGxlLnR4dAAwMDAwNjQ0MDAwMDAxADAwNzc2MgAgMAB1c3RhcgAwU25ldC5EZXBsb3kKAAkA8AXwDwEqiDekBoB03Ao/tQFwrFzGJuAF",
}


@unittest.skipUnless(sys.platform == "linux", "需要 Linux 文件系统和 /bin/sh")
class FileExtractTests(unittest.TestCase):
    """运行原始嵌入脚本，所有读写均限制在单个测试的临时目录内。"""

    def setUp(self):
        """隔离压缩包、目标和上级目录，覆盖非 ASCII 和引号。"""
        scope = tempfile.TemporaryDirectory()
        self.addCleanup(scope.cleanup)
        self.root = Path(scope.name)
        self.folder = self.root / "部署 '包'"
        self.folder.mkdir()
        self.destination = self.folder / "解压 结果"

    def extract(self, source, destination=None, *, success=True, env=None):
        """按 SSH 调用约定传入路径，检查结果、源包不变和失败时无残留。"""
        destination = destination or self.destination
        before = set(self.root.rglob("*"))
        original = source.read_bytes()
        encoded = base64.b64encode
        prefix = (b"encoded_path='" + encoded(bytes(source)) + b"'\nencoded_destination='" +
                  encoded(bytes(destination)) + b"'\n")
        result = subprocess.run(["/bin/sh", "-s"], input=prefix + SOURCE.read_bytes(),
                                capture_output=True, timeout=15, cwd=self.root, env=env)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(source.read_bytes(), original)
        status = result.stdout.decode().strip()
        if success:
            self.assertEqual(status, "SNET_EXTRACTED", result.stderr)
            self.assertTrue(destination.is_dir())
            self.assertFalse(destination.is_symlink())
        else:
            self.assertRegex(status, r"^SNET_[A-Z_]+$")
            self.assertNotEqual(status, "SNET_EXTRACTED")
            self.assertEqual(set(self.root.rglob("*")), before)
        return status

    def make_zip(self, name="配置/文件.txt"):
        """先写入正常项目，让后续异常能验证部分解压结果会被清理。"""
        source = self.folder / "部署 '资料'.ZIP"
        with zipfile.ZipFile(source, "w", zipfile.ZIP_DEFLATED) as archive:
            archive.writestr("README.txt", DATA)
            archive.writestr(name, DATA)
        return source

    def test_zip(self):
        """中文、空格、单引号和大写扩展名可原样传递。"""
        self.extract(self.make_zip())
        self.assertEqual((self.destination / "配置/文件.txt").read_bytes(), DATA)

    def test_missing_python(self):
        """模拟没有 python3 的命令环境，验证明确提示。"""
        self.assertEqual(self.extract(self.make_zip(), success=False, env={"PATH": ""}), "SNET_NO_PYTHON")

    def test_tar(self):
        """保留相对目录层级并处理 tar 创建时常见的 ./ 前缀。"""
        formats = {"tar": "", "tar.gz": "gz", "tgz": "gz", "tar.bz2": "bz2", "tbz2": "bz2",
                   "tbz": "bz2", "tar.xz": "xz", "txz": "xz", "tar.lzma": ""}
        for suffix, codec in formats.items():
            with self.subTest(suffix=suffix):
                source = self.folder / ("backup." + suffix)
                with tarfile.open(source, "w:" + codec) as archive:
                    item = tarfile.TarInfo("./配置/data.txt")
                    item.size = len(DATA)
                    item.mode = 0o6755
                    archive.addfile(item, io.BytesIO(DATA))
                if suffix == "tar.lzma":
                    source.write_bytes(lzma.compress(source.read_bytes(), format=lzma.FORMAT_ALONE))
                target = self.folder / ("out-" + suffix)
                self.extract(source, target)
                output = target / "配置/data.txt"
                self.assertEqual(output.read_bytes(), DATA)
                self.assertEqual(stat.S_IMODE(output.stat().st_mode), 0o700)

    def test_single_stream(self):
        """单文件压缩流去掉压缩后缀，保留原始文件扩展名。"""
        for suffix, codec in (("gz", gzip), ("bz2", bz2), ("xz", lzma), ("lzma", lzma)):
            with self.subTest(suffix=suffix):
                source = self.folder / ("data.txt." + suffix)
                source.write_bytes(lzma.compress(DATA, format=lzma.FORMAT_ALONE) if suffix == "lzma" else codec.compress(DATA))
                target = self.folder / suffix
                self.extract(source, target)
                self.assertEqual((target / "data.txt").read_bytes(), DATA)

    def test_libarchive(self):
        """验证 RAR4、RAR5、7z 和 Zstandard，缺少系统依赖时单独跳过。"""
        try:
            ctypes.CDLL("libarchive.so.13")
        except OSError:
            source = self.folder / "sample.7z"
            source.write_bytes(base64.b64decode(SAMPLES[source.name]))
            self.assertEqual(self.extract(source, success=False), "SNET_NO_LIBARCHIVE")
            self.skipTest("缺少 libarchive.so.13")
        for name, payload in {**SAMPLES, "sample.tzst": SAMPLES["sample.tar.zst"]}.items():
            with self.subTest(name=name):
                source = self.folder / name
                source.write_bytes(base64.b64decode(payload))
                target = self.folder / ("out-" + name)
                self.extract(source, target)
                if name == "rar5.rar":
                    self.assertEqual((target / "hello.txt").read_bytes(), b"Snet.Deploy archive test\n")
                else:
                    self.assertEqual((target / "sample.txt").read_bytes(), DATA)

    def test_destination_exists(self):
        """已有空目录、文件、链接均不能被替换。"""
        source = self.make_zip()
        self.destination.mkdir()
        self.assertEqual(self.extract(source, success=False), "SNET_EXISTS")
        self.destination.rmdir()
        self.destination.write_bytes(b"keep")
        self.extract(source, success=False)
        self.assertEqual(self.destination.read_bytes(), b"keep")
        self.destination.unlink()
        self.destination.symlink_to(self.root)
        self.extract(source, success=False)
        self.assertTrue(self.destination.is_symlink())

    def test_read_only_folder(self):
        """不可写的目录应提示检查权限，且不留下解压结果。"""
        if os.geteuid() == 0:
            self.skipTest("需要普通用户")
        source = self.make_zip()
        self.folder.chmod(0o500)
        self.addCleanup(self.folder.chmod, 0o700)
        self.assertEqual(self.extract(source, success=False), "SNET_DENIED")

    def test_duplicate(self):
        """路径规范化后同名的成员不能覆盖先前文件。"""
        self.assertEqual(self.extract(self.make_zip("./README.txt"), success=False), "SNET_DUPLICATE")

    def test_corrupt(self):
        """损坏的压缩包不能生成空的结果目录。"""
        for suffix in ("zip", "tar.gz", "gz"):
            with self.subTest(suffix=suffix):
                source = self.folder / ("broken." + suffix)
                source.write_bytes(b"broken")
                self.assertEqual(self.extract(source, success=False), "SNET_INVALID")

    def test_oversized_header(self):
        """只有头部的超限条目应在读取文件体之前被拒绝。"""
        source = self.folder / "large.tar"
        item = tarfile.TarInfo("data")
        item.size = 9 << 30
        source.write_bytes(item.tobuf())
        self.assertEqual(self.extract(source, success=False), "SNET_LIMIT")

    def test_invalid_name(self):
        """禁止越界成员和无法经文件页管理的路径。"""
        for name in ("../escape", str(self.root / "absolute"), "a/../../escape", "bad\\path", "bad\nname"):
            with self.subTest(name=name):
                self.assertEqual(self.extract(self.make_zip(name), success=False), "SNET_UNSAFE")

    def test_zip_link(self):
        """禁止将 ZIP 中的链接写到结果目录。"""
        link = zipfile.ZipInfo("link")
        link.create_system = 3
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        self.extract(self.make_zip(link), success=False)

    def test_tar_special(self):
        """拒绝软链接、硬链接和管道。"""
        for kind in (tarfile.SYMTYPE, tarfile.LNKTYPE, tarfile.FIFOTYPE):
            with self.subTest(kind=kind):
                source = self.folder / "special.tar"
                with tarfile.open(source, "w") as archive:
                    item = tarfile.TarInfo("special")
                    item.type = kind
                    item.linkname = "sample.txt"
                    archive.addfile(item)
                self.extract(source, success=False)

    def test_source_and_parent_links(self):
        """压缩包本身和上级目录均须是真实路径。"""
        source = self.make_zip()
        link = self.folder / "link.zip"
        link.symlink_to(source)
        self.extract(link, success=False)
        alias = self.root / "alias"
        alias.symlink_to(self.folder)
        self.extract(alias / source.name, alias / "out", success=False)


if __name__ == "__main__":
    unittest.main()
