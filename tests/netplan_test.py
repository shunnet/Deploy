"""离线事务回归。python -B tests/netplan_test.py -v，依赖 PyYAML，不执行系统命令。"""

import base64
import contextlib
import importlib.util
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import uuid


SOURCE = Path(__file__).resolve().parents[1] / "Snet.Deploy" / "services" / "netplan.py"
SPEC = importlib.util.spec_from_file_location("network_plan", SOURCE)
plan = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(plan)
CONFIG = b"""network:
  version: 2
  ethernets:
    enp1s0:
      dhcp4: true
      addresses:
        - 192.0.2.10/24
        - 2001:db8::8/64
      routes:
        - {to: default, via: 192.0.2.1}
      nameservers: {addresses: [192.0.2.1]}
    enp2s0: {} # spare
"""
SSH = "192.0.2.20 50000 192.0.2.11 22"
NEXT = SSH.replace("50000", "50001")
STATIC = "192.0.2.10/24"
NEW = "192.0.2.15/24"


def address(cidr):
    """生成 ip -j addr 的单个地址。"""
    host, prefix = cidr.split("/")
    return dict(family="inet6" if ":" in host else "inet", local=host, prefixlen=int(prefix))


class NetworkPlanTests(unittest.TestCase):
    """在独立临时目录和虚拟命令下覆盖试运行、确认及恢复。"""

    def setUp(self):
        """隔离文件、锁、系统权限和所有外部进程，避免访问本机网络。"""
        scope = contextlib.ExitStack()
        self.addCleanup(scope.close)
        root = Path(scope.enter_context(tempfile.TemporaryDirectory()))
        scope.enter_context(patch.multiple(plan, create=True, LIB=root / "lib", ETC=root / "etc",
            RUN=root / "run", STATE=root / "backup", PENDING=root / "pending", SNET_SOURCE=SOURCE.read_bytes(),
            physical=lambda name, row: name.startswith("en"), trusted=lambda info: True,
            run=self.command, lock=lambda wait: contextlib.nullcontext(), SETTLE_SECONDS=0))
        scope.enter_context(patch.object(os, "geteuid", create=True, return_value=0))
        scope.enter_context(patch.object(plan.shutil, "which", return_value="simulated"))
        scope.enter_context(patch.object(plan.subprocess, "run", side_effect=AssertionError("unexpected command")))
        plan.STATE.mkdir()
        plan.ETC.mkdir()
        self.path = plan.ETC / "10-ethernet.yaml"
        self.path.write_bytes(CONFIG)
        self.rows = [dict(ifname="enp1s0", address="02:00:00:00:00:01", flags=["LOWER_UP"],
                          addr_info=[address("192.0.2.11/24"), address(STATIC), address("2001:db8::8/64")]),
                     dict(ifname="enp2s0", address="02:00:00:00:00:02", flags=["LOWER_UP"], addr_info=[]),
                     dict(ifname="lo", addr_info=[])]
        self.calls = []
        self.fail_code = None
        self.routes = []

    def command(self, args, error, timeout=12):
        """仅回放指定命令。试用必须在计时器启动后才可应用。"""
        self.calls.append(args)
        if self.fail_code == error:
            raise plan.Rejected(error)
        if args[:4] == ["ip", "-j", "-4", "route"]:
            return json.dumps(self.routes).encode()
        if args[0] == "ip":
            return json.dumps(self.rows).encode()
        if args[:2] == ["netplan", "generate"]:
            self.assertEqual(args[2], "--root-dir")
            self.assertEqual(Path(args[3]).parent, plan.STATE)
            self.assertTrue((Path(args[3]) / "etc/netplan" / self.path.name).is_file())
        elif args[0] == "arping":
            if args[1] == "-V":
                return b"arping from iputils"
            self.assertEqual(args[1], "-D")
        elif args[0] == "systemd-run":
            self.timer = args[-3:]
            self.assertEqual(Path(args[-4]).read_bytes(), SOURCE.read_bytes())
            self.assertIn("--on-active=120s", args)
            self.assertFalse(plan.PENDING.exists())
            self.assertFalse(list(plan.RUN.glob("*.yaml")))
        elif args[:2] == ["netplan", "apply"]:
            self.assertEqual(self.timer[0], "rollback")
            self.assertTrue(plan.PENDING.exists())
        else:
            self.assertEqual(args[:2], ["systemctl", "stop"])
        return b""

    def snapshot(self):
        """通过正式入口获取只读快照。"""
        return plan.handle("read", "", SSH)

    def request(self, old="", new=NEW, device="enp1s0"):
        """模拟应用提交的 JSON 数据。"""
        request = dict(device=device, id=uuid.uuid4().hex, revision=self.snapshot()["revision"], old=old, new=new)
        return base64.b64encode(json.dumps(request).encode()).decode()

    def test_read(self):
        info = self.snapshot()["interfaces"]
        self.assertEqual(info["enp1s0"], dict(editable=True, reason="", dhcp4=True,
            addresses=[STATIC, "2001:db8::8/64"], protectedAddresses=[], gateway="192.0.2.1", dns=["192.0.2.1"]))
        self.assertEqual(info["lo"]["reason"], "virtual")
        self.assertTrue(info["enp2s0"]["editable"])
        self.assertTrue(all(call[0] == "ip" for call in self.calls))

    def test_bridge_addresses(self):
        """虚拟接口展示未生效的持久地址，并参与本机地址冲突检查。"""
        (plan.ETC / "20-bridge.yaml").write_text(
            "network: {version: 2, bridges: {br0: {addresses: [" + NEW + "]}}}")
        self.rows.append(dict(ifname="br0", addr_info=[]))
        bridge = self.snapshot()["interfaces"]["br0"]
        self.assertEqual(bridge["addresses"], [NEW])
        self.assertFalse(bridge["editable"])
        with self.assertRaisesRegex(plan.Rejected, "duplicate"):
            plan.handle("apply", self.request(), SSH)
        self.assertFalse(plan.PENDING.exists())

    def test_commit_and_stale_timer(self):
        payload = self.request()
        result = plan.handle("apply", payload, SSH)
        self.assertEqual(self.path.read_bytes(), CONFIG)
        self.assertEqual((Path(result["backup"]) / "original").read_bytes(), CONFIG)
        self.assertEqual(self.snapshot()["interfaces"]["enp1s0"]["reason"], "pending")
        with self.assertRaisesRegex(plan.Rejected, "busy"):
            plan.handle("apply", self.request(), SSH)
        self.rows[0]["addr_info"].append(address(NEW))
        self.assertEqual(plan.handle("confirm", payload, NEXT), result)
        self.assertFalse(plan.PENDING.exists())
        self.assertFalse((plan.RUN / self.path.name).exists())
        self.assertIn(b"# spare", self.path.read_bytes())
        self.assertEqual(self.snapshot()["interfaces"]["enp1s0"]["addresses"], [STATIC, "2001:db8::8/64", NEW])
        with self.assertRaisesRegex(plan.Rejected, "expired"):
            plan.handle(*self.timer)

    def test_edit_and_remove(self):
        for old, new in [(STATIC, NEW), (NEW, "")]:
            payload = self.request(old, new)
            result = plan.handle("apply", payload, SSH)
            self.rows[0]["addr_info"].remove(address(old))
            if new:
                self.rows[0]["addr_info"].append(address(new))
            self.assertEqual(plan.handle("confirm", payload, NEXT), result)
        self.assertEqual(self.snapshot()["interfaces"]["enp1s0"]["addresses"], ["2001:db8::8/64"])
        self.assertEqual(sum(call[:2] == ["arping", "-D"] for call in self.calls), 1)

    def test_unconfigured(self):
        self.path.write_bytes(CONFIG.replace(b"    enp2s0: {} # spare\n", b""))
        payload = self.request(device="enp2s0")
        result = plan.handle("apply", payload, SSH)
        self.rows[1]["addr_info"].append(address(NEW))
        self.assertEqual(plan.handle("confirm", payload, NEXT), result)
        self.assertEqual(self.snapshot()["interfaces"]["enp2s0"]["addresses"], [NEW])

    def test_cloud_overlay(self):
        self.path = self.path.rename(plan.ETC / "50-cloud-init.yaml")
        self.assertIn(STATIC, self.snapshot()["interfaces"]["enp1s0"]["protectedAddresses"])
        with self.assertRaisesRegex(plan.Rejected, "read_only"):
            plan.handle("apply", self.request(old=STATIC), SSH)
        for old, new in [("", NEW), (NEW, "")]:
            payload = self.request(old, new)
            result = plan.handle("apply", payload, SSH)
            if new:
                self.rows[0]["addr_info"].append(address(NEW))
            else:
                self.rows[0]["addr_info"].remove(address(NEW))
            self.assertEqual(plan.handle("confirm", payload, NEXT), result)
            self.assertEqual(self.path.read_bytes(), CONFIG)
            self.assertNotIn(STATIC.encode(), (plan.ETC / "99-snet-enp1s0.yaml").read_bytes())

    def test_trial_drift_and_timeout(self):
        payload = self.request()
        result = plan.handle("apply", payload, SSH)
        self.path.write_bytes(CONFIG + b"# admin\n")
        (plan.RUN / "external.yaml").write_bytes(b"[invalid")
        self.assertEqual(plan.handle(*self.timer), result)
        self.assertEqual(plan.handle("rollback", payload, SSH), result)
        self.assertFalse((plan.RUN / self.path.name).exists())
        self.assertEqual(self.path.read_bytes(), CONFIG + b"# admin\n")
        self.assertTrue((plan.RUN / "external.yaml").exists())

    def test_confirmation_rejected(self):
        for failure in ("same_session", "missing_new", "lost_ipv6", "deadline", "changed_mac", "drift"):
            with self.subTest(failure=failure):
                payload = self.request()
                result = plan.handle("apply", payload, SSH)
                original = json.loads(json.dumps(self.rows))
                if failure != "missing_new":
                    self.rows[0]["addr_info"].append(address(NEW))
                if failure == "lost_ipv6":
                    self.rows[0]["addr_info"].remove(address("2001:db8::8/64"))
                if failure == "changed_mac":
                    self.rows[0]["address"] = "02:00:00:00:00:11"
                if failure == "drift":
                    self.path.write_bytes(CONFIG + b"# external\n")
                with patch.object(plan.time, "monotonic", return_value=plan.time.monotonic() +
                                  (121 if failure == "deadline" else 0)):
                    reply = plan.handle("confirm", payload, SSH if failure == "same_session" else NEXT)
                self.assertEqual(reply, dict(error="reverted", **result))
                self.assertEqual(self.path.read_bytes(), CONFIG + (b"# external\n" if failure == "drift" else b""))
                self.assertFalse(plan.PENDING.exists())
                self.path.write_bytes(CONFIG)
                self.rows = original

    def test_interrupt_commit(self):
        result = plan.handle("apply", self.request(), SSH)
        self.path.write_bytes((Path(result["backup"]) / "candidate").read_bytes())
        self.assertEqual(plan.handle(*self.timer), result)
        self.assertEqual(self.path.read_bytes(), CONFIG)

    def test_unrelated_address_loss(self):
        """SSH 仍可用时，辅助地址和现用租约也不能静默丢失。"""
        for attrs in [{}, {"dynamic": True}, {"protocol": "dhcp"}]:
            with self.subTest(flags=attrs):
                original = list(self.rows[0]["addr_info"])
                self.rows[0]["addr_info"].append(dict(address("192.0.2.60/24"), **attrs))
                payload = self.request()
                result = plan.handle("apply", payload, SSH)
                self.rows[0]["addr_info"] = original + [address(NEW)]
                self.assertEqual(plan.handle("confirm", payload, NEXT), dict(error="reverted", **result))
                self.assertFalse(plan.PENDING.exists())
                self.assertEqual(self.path.read_bytes(), CONFIG)
                self.rows[0]["addr_info"] = original

    def test_lease_renewal(self):
        """目标卡重配后可以重新取租，等待期间不应写入永久配置。"""
        self.rows[0]["addr_info"].append(dict(address("192.0.2.60/24"), dynamic=True))
        payload = self.request()
        result = plan.handle("apply", payload, SSH)
        self.rows[0]["addr_info"][-1] = address(NEW)

        def renew(delay):
            self.assertEqual(self.path.read_bytes(), CONFIG)
            self.assertTrue(plan.PENDING.exists())
            self.rows[0]["addr_info"].append(dict(address("192.0.2.61/24"), dynamic=True))

        with patch.object(plan, "SETTLE_SECONDS", 6), patch.object(plan.time, "sleep", side_effect=renew) as wait:
            self.assertEqual(plan.handle("confirm", payload, NEXT), result)
            wait.assert_called_once()
        self.assertNotIn(b"192.0.2.61", self.path.read_bytes())
        self.assertTrue(self.snapshot()["interfaces"]["enp1s0"]["dhcp4"])

    def test_settle_deadline(self):
        """临近主机恢复时限时，等待新地址不得额外延长事务。"""
        payload = self.request()
        result = plan.handle("apply", payload, SSH)
        now = json.loads((Path(result["backup"]) / "state.json").read_text())["deadline"] - 0.125

        def advance(delay):
            nonlocal now
            now += delay

        with contextlib.ExitStack() as scope:
            scope.enter_context(patch.object(plan, "SETTLE_SECONDS", 6))
            scope.enter_context(patch.object(plan.time, "monotonic", side_effect=lambda: now))
            wait = scope.enter_context(patch.object(plan.time, "sleep", side_effect=advance))
            self.assertEqual(plan.handle("confirm", payload, NEXT), dict(error="reverted", **result))
            wait.assert_called_once_with(0.125)
        self.assertEqual(self.path.read_bytes(), CONFIG)
        self.assertFalse(plan.PENDING.exists())

    def test_disconnect_while_settling(self):
        """客户端在确认期间退出，独立定时器应仍能撤下临时覆盖。"""
        payload = self.request()
        result = plan.handle("apply", payload, SSH)
        with patch.object(plan, "SETTLE_SECONDS", 6), patch.object(plan.time, "sleep", side_effect=SystemExit):
            with self.assertRaises(SystemExit):
                plan.handle("confirm", payload, NEXT)
        self.assertTrue(plan.PENDING.exists())
        self.assertEqual(plan.handle(*self.timer), result)
        self.assertFalse(plan.PENDING.exists())
        self.assertEqual(self.path.read_bytes(), CONFIG)

    def test_before_write_guards(self):
        stale = self.request()
        self.path.write_bytes(CONFIG + b"# changed\n")
        with self.assertRaisesRegex(plan.Rejected, "stale"):
            plan.handle("apply", stale, SSH)
        for bad, error in [("192.0.2.11/24", "ssh_protected"), ("192.0.2.1/24", "invalid_address"),
                           ("192.0.2.10/27", "duplicate"), ("192.0.2.255/24", "invalid_address"),
                           ("192.0.2.13/24;id", "invalid_address"), ("127.0.0.1/24", "invalid_address")]:
            with self.assertRaisesRegex(plan.Rejected, error):
                plan.handle("apply", self.request(new=bad), SSH)
        self.assertFalse(plan.PENDING.exists())
        self.assertFalse(any(call[0] == "systemd-run" for call in self.calls))

    def test_command_errors(self):
        for error in ("generate_failed", "arp_unavailable", "timer_failed", "apply_failed"):
            self.fail_code = error
            with self.assertRaisesRegex(plan.Rejected, error):
                plan.handle("apply", self.request(), SSH)
            self.assertFalse(plan.PENDING.exists())
            self.assertFalse((plan.RUN / self.path.name).exists())
            self.assertEqual(self.path.read_bytes(), CONFIG)

    def test_duplicate_detection(self):
        payload = self.request()
        self.routes = [{"gateway": "192.0.2.15"}]
        with self.assertRaisesRegex(plan.Rejected, "invalid_address"):
            plan.handle("apply", payload, SSH)
        self.routes.clear()
        with patch.object(plan.shutil, "which", side_effect=lambda name: name != "arping"):
            with self.assertRaisesRegex(plan.Rejected, "missing_arping"):
                plan.handle("apply", payload, SSH)
        with patch.object(plan, "run", side_effect=self.duplicate):
            with self.assertRaisesRegex(plan.Rejected, "duplicate"):
                plan.handle("apply", payload, SSH)
        self.assertFalse(plan.PENDING.exists())
        self.assertFalse(any(call[0] == "systemd-run" for call in self.calls))

    def duplicate(self, args, error, timeout=12):
        """仅对指定单个地址模拟 ARP 冲突。"""
        if args[:2] == ["arping", "-D"]:
            self.assertEqual(args[-1], NEW.split("/")[0])
            raise plan.Rejected("duplicate")
        return self.command(args, error)

    def test_failed_rollback_retry(self):
        result = plan.handle("apply", self.request(), SSH)
        self.fail_code = "rollback_failed"
        with self.assertRaises(SystemExit):
            plan.handle(*self.timer)
        self.assertTrue(plan.PENDING.exists())
        self.assertFalse((plan.RUN / self.path.name).exists())
        self.fail_code = None
        self.assertEqual(plan.handle(*self.timer), result)
        self.assertFalse(plan.PENDING.exists())

    def test_yaml_variants(self):
        for item in ("", " {}", " {dhcp4: true}", "\n      dhcp4: true", " {addresses: [192.0.2.3/24]}"):
            data = ("network:\n  ethernets:\n    enp1s0:" + item + "\n").encode()
            result = plan.patch(data, "ethernets", "enp1s0", [NEW])
            self.assertEqual(plan.parse(result)[0]["ethernets"]["enp1s0"]["addresses"], [NEW])
        for invalid in (b"network: {version: 2, version: 3}", b"network: [broken", b"network: &alias {}"):
            with self.assertRaisesRegex(plan.Rejected, "invalid_config"):
                plan.parse(invalid)

    def test_ambiguous_definitions(self):
        (plan.ETC / "20-external.yaml").write_bytes(b"network:\n  ethernets:\n    extra: {match: {name: 'en*'}}\n")
        self.assertEqual(self.snapshot()["interfaces"]["enp1s0"]["reason"], "ambiguous")
        with self.assertRaisesRegex(plan.Rejected, "read_only"):
            plan.handle("apply", self.request(), SSH)


if __name__ == "__main__":
    unittest.main()
