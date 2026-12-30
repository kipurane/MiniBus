"""Offline checks for isolated Aspire verification."""

import io
import os
import subprocess
import sys
import unittest
from unittest.mock import Mock, patch

import verify_aspire as aspire


class AspireTests(unittest.TestCase):
    ports = {key: i for i, key in enumerate([*aspire.INFRA.values(), *aspire.EXTRA], 31000)}

    def test_isolated_apphost_uses_verification_runtime_over_inherited_setting(self):
        for runtime, inherited in (("podman", "docker"), ("docker", "podman")):
            with self.subTest(runtime=runtime), patch.dict(aspire.runner, RUNTIME=runtime), \
                    patch.dict(os.environ, ASPIRE_CONTAINER_RUNTIME=inherited):
                self.assertEqual(aspire.environment("private", self.ports)["ASPIRE_CONTAINER_RUNTIME"], runtime)

    def test_connections_match_allocated_ports_without_inherited_targets(self):
        with patch.dict(os.environ, ServiceBus="external", BillingSql="external",
                        AzureWebJobsStorage="external", MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS="true"):
            env = aspire.environment("private", self.ports)
        self.assertNotIn("ServiceBus", env)
        self.assertNotIn("BillingSql", env)
        self.assertNotIn("AzureWebJobsStorage", env)
        self.assertNotIn("MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS", env)
        self.assertIn(f"localhost:{self.ports[5672]}", env["Parameters__servicebus-connection-string"])
        self.assertIn(f",{self.ports[1433]}", env["Parameters__billing-sql"])
        for name, target in aspire.INFRA.items():
            self.assertEqual(env["Ports__" + name], str(self.ports[target]))

    def test_only_dispatched_operations_for_the_seed_and_matching_reservation_pass(self):
        invoice = "invoice-" + "a" * 32
        inbox = [{"messageId": "seed"}, {"messageId": "event"}]
        outbox = [{"messageType": kind, "incomingMessageId": "seed", "outgoingMessageId": key,
                   "dispatchedUtc": "now"} for kind, key in (
                       ("billing.invoice-created", "event"), ("billing.send-invoice-receipt", "receipt"),
                       ("inventory.reserve", "inventory"))]
        outbox.append({"messageType": "billing.invoice-payment-timeout", "incomingMessageId": "event",
                       "dueTime": "later", "dispatchedUtc": "now"})
        saga = [{"correlationId": invoice, "isCompleted": False}]
        rows = [inbox, outbox, saga]
        reservations = set()

        def missing():
            return aspire.missing_effects(rows, invoice, "seed", reservations)

        aspire.observe(io.StringIO("MINIBUS_RESERVED invoice-" + "b" * 32 + "\n"), reservations)
        self.assertEqual(missing(), ["Inventory reservation"])
        aspire.observe(io.StringIO("MINIBUS_RESERVED " + invoice + "\n"), reservations)
        self.assertEqual(missing(), [])
        for row in outbox:
            row["dispatchedUtc"] = None
            self.assertTrue(missing())
            row["dispatchedUtc"] = "now"
        outbox[-1]["incomingMessageId"] = "other"
        self.assertIn("timeout dispatch", missing())
        saga[0]["correlationId"] = "other"
        self.assertIn("active saga", missing())
        inbox.clear()
        self.assertIn("Billing inbox", missing())

    def test_showcase_ignores_external_targets_and_requires_all_probes(self):
        ports = dict.fromkeys([*aspire.INFRA.values(), *aspire.EXTRA, "Showcase"], 32001)
        with patch.dict(os.environ, ShowcaseSql="external", ShowcaseDirectory="external", Ports__Showcase="1",
                        InventoryReservationsSql="external", INVENTORYRESERVATIONSSCHEMA="external"):
            env = aspire.environment("private", ports)
        for key in ("ShowcaseSql", "ShowcaseDirectory", "Ports__Showcase",
                    "InventoryReservationsSql", "INVENTORYRESERVATIONSSCHEMA"):
            self.assertNotIn(key, set(env))

        def check_startup(process, stage, pending, seconds):
            self.assertEqual(pending(), ["showcase SQL, broker management, DLQ and journal"])
            raise SystemExit("blocked")

        with patch.object(aspire, "wait_for", side_effect=check_startup), \
             patch.object(aspire, "request", side_effect=lambda port, path="/": None if path == "/ready" else True), \
             patch.object(aspire, "records", return_value=[[], [], []]), \
             patch.dict(aspire.runner, isolated_ready=lambda *_: True), patch("subprocess.run") as seed:
            with self.assertRaisesRegex(SystemExit, "blocked"):
                aspire.verify(Mock(stdout=io.StringIO("")), "private", ports, env)
            seed.assert_not_called()

    def test_showcase_timeout_and_cancellation_stop_only_the_owned_process(self):
        for failure in ("timeout", "cancel"):
            with self.subTest(failure=failure), patch.dict(aspire.runner, probe=lambda *_: ""):
                with subprocess.Popen([sys.executable, "-c", "import time; time.sleep(20)"]) as existing:
                    try:
                        with aspire.launch_owned([sys.executable, "-c", "import time; time.sleep(20)"]) as owned:
                            def pending():
                                if failure == "cancel":
                                    raise SystemExit(143)
                                return ["showcase"]
                            with self.assertRaises(SystemExit) as result:
                                try:
                                    aspire.wait_for(owned, "startup", pending, 0)
                                finally:
                                    aspire.stop(owned, "private")
                            self.assertIsNotNone(owned.poll())
                            self.assertIsNone(existing.poll())
                            if failure == "cancel":
                                self.assertEqual(result.exception.code, 143)
                            else:
                                self.assertIn("timed out", str(result.exception))
                    finally:
                        existing.terminate()

    def test_missing_acceptance_prevents_build_or_start(self):
        with patch.dict(os.environ, ACCEPT_EULA="N"), patch("subprocess.Popen") as launch:
            with self.assertRaisesRegex(SystemExit, "ACCEPT_EULA"):
                aspire.main()
            launch.assert_not_called()

    def test_timeout_and_process_exit_stop_polling(self):
        process = Mock(returncode=1)
        process.poll.return_value = None
        with self.assertRaisesRegex(SystemExit, "timed out waiting for Billing"):
            aspire.wait_for(process, "startup", lambda: ["Billing"], 0)
        process.poll.return_value = 1
        with self.assertRaisesRegex(SystemExit, "AppHost exited"):
            aspire.wait_for(process, "startup", lambda: [], 1)

    def test_unready_tooling_blocks_the_seed(self):
        process = Mock(stdout=io.StringIO(""))
        ports = dict.fromkeys([*aspire.INFRA.values(), *aspire.EXTRA], 1)

        def check_startup(process, stage, pending, seconds):
            self.assertEqual(pending(), ["schema and SQL tooling"])
            raise SystemExit("blocked")

        with patch.object(aspire, "wait_for", side_effect=check_startup), \
             patch.object(aspire, "request", return_value=True), \
             patch.object(aspire, "records", return_value=[[], None, []]), \
             patch.dict(aspire.runner, isolated_ready=lambda *_: True), patch("subprocess.run") as seed:
            with self.assertRaisesRegex(SystemExit, "blocked"):
                aspire.verify(process, "private", ports, {})
            seed.assert_not_called()

    def test_cleanup_waits_for_network_and_only_removes_owned_containers(self):
        calls = []
        owned = "private-servicebus-emulator"
        shared = "minibus-billing-servicebus-emulator"
        networks = iter(["aspire-session-network-run", "other"])

        def probe(runtime, command, *args):
            calls.append((command, args))
            if command == "inspect":
                return '{"aspire-session-network-run":{}}'
            if command == "ps":
                return shared if any(call[0] == "rm" for call in calls) else shared + "\n" + owned
            if command == "network" and args[0] == "ls":
                return next(networks)
            return ""

        with patch.dict(aspire.runner, probe=probe), patch("time.sleep"), \
                patch("sys.platform", "win32"), patch.object(aspire, "stop_owned"):
            aspire.stop(Mock(), "private")
        self.assertEqual([args for cmd, args in calls if cmd == "rm"], [("-f", owned)])
        self.assertEqual([args for cmd, args in calls if cmd == "network" and args[0] == "rm"],
                         [("rm", "aspire-session-network-run")])

    def test_cleanup_error_preserves_cancellation(self):
        with patch("subprocess.Popen"), patch.object(aspire, "verify", side_effect=SystemExit(143)), \
             patch.object(aspire, "stop", side_effect=SystemExit("failed")), \
             patch("sys.stderr", new_callable=io.StringIO) as errors:
            with self.assertRaises(SystemExit) as result:
                aspire.run_host("private", {}, {})
            self.assertEqual(result.exception.code, 143)
            self.assertIn("Cleanup incomplete", errors.getvalue())

    def test_seed_failure_suppresses_child_output(self):
        process = Mock(stdout=io.StringIO("login token secret\n"), returncode=None)
        process.poll.return_value = None
        ports = dict.fromkeys([*aspire.INFRA.values(), *aspire.EXTRA], 1)
        with patch.object(aspire, "wait_for"), patch("subprocess.run", return_value=Mock(
                stdout="private secret", returncode=1)), patch("sys.stdout", new_callable=io.StringIO) as log:
            with self.assertRaises(SystemExit) as failure:
                aspire.verify(process, "name", ports, {"Parameters__servicebus-connection-string": "secret"})
            self.assertNotIn("secret", str(failure.exception) + log.getvalue())


if __name__ == "__main__":
    unittest.main()
