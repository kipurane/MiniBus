"""Offline regression checks for the local integration command."""

import io
import json
import os
import shutil
import signal
import runpy
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, call, patch

runner = runpy.run_path(str(Path(__file__).with_name("run-integration.py")))


class PreflightTests(unittest.TestCase):
    def test_shell_reports_missing_tools_and_suppresses_failures(self):
        script = Path(__file__).with_name("test-integration.sh")
        with tempfile.TemporaryDirectory() as directory:
            for name in ("bash", "dirname", "python3"):
                Path(directory, name).symlink_to(shutil.which(name))
            env = dict(os.environ, PATH=directory, MINIBUS_CONTAINER_RUNTIME="docker",
                       MINIBUS_SQLSERVER_TEST_CONNECTION_STRING="private-value")
            docker = Path(directory, "docker")
            docker.write_text('#!/bin/sh\necho private-value >&2\necho private-value\nexit 1\n')
            docker.chmod(0o755)
            result = subprocess.run([str(script), "--preflight"], env=env, text=True,
                                    capture_output=True, check=True)
            self.assertNotIn("private-value", result.stdout + result.stderr)
            for label in ("docker", ".NET SDK", "Functions", "Aspire launch", "SqlServerIntegrationTests"):
                self.assertIn(label + " blocked", result.stdout)
            self.assertIn("Live Azure Service Bus skipped", result.stdout)
            self.assertEqual(subprocess.run([str(script), "--preflight", "--solution"], env=env,
                                            capture_output=True).returncode, 2)

    def test_api_timeout_is_sanitized_and_blocks_both_workflows(self):
        with patch("shutil.which", return_value="installed"), patch("sys.platform", "darwin"), \
             patch.dict(runner["preflight"].__globals__, RUNTIME="podman", port_state=lambda port: "free"), \
             patch("subprocess.run", side_effect=subprocess.TimeoutExpired("private-value", 10)), \
             patch("sys.stdout", new_callable=io.StringIO) as report:
            runner["preflight"]()
            self.assertNotIn("private-value", report.getvalue())
            self.assertIn("podman blocked", report.getvalue())
            self.assertIn("Aspire launch blocked", report.getvalue())
            self.assertIn("SqlServerIntegrationTests blocked", report.getvalue())

    def report(self, owner=None, busy=(), accept="N", healthy=True, topology=True, wrong_port=False,
               compose=True, functions=True, timeout="180", port_errors=(None, None),
               node="v24.24.0", sdks="10.0.405 [/sdk]"):
        preflight = runner["preflight"]
        names = {}
        listening = set(busy)
        if owner:
            for service, (image, ports) in runner["SERVICES"].items():
                name = service.replace("minibus-", "minibus-aspire-") if owner == "Aspire" else service
                listening.update(ports)
                mappings = {f"{target}/tcp": [{"HostIp": "0.0.0.0", "HostPort": str(host)}]
                            for host, target in ports.items()}
                if wrong_port and 14333 in ports:
                    mappings["1433/tcp"][0]["HostPort"] = "14334"
                names[name] = f"mcr.microsoft.com/{image}:latest true {json.dumps(mappings)}"
                if 14333 in ports:
                    names[name] += " healthy" if healthy else " unhealthy"

        def probe(*args):
            if args == ("dotnet", "--list-sdks"):
                return sdks
            if args == ("node", "--version"):
                return node
            if args == ("docker", "compose", "version"):
                return "ok" if compose else None
            if args in (("dotnet", "--version"), ("docker", "info")):
                return "ok"
            if args == ("docker", "ps", "--format", "{{.Names}}"):
                return "\n".join(names)
            if args[:3] == ("docker", "inspect", "--format"):
                return "start" if "StartedAt" in args[3] else names[args[4]]
            if args[:4] == ("docker", "logs", "--since", "start"):
                return "User defined entities created for SB Emulator\nEmulator Service is Successfully Up!" if topology else ""
            self.fail("Unexpected command")

        allocate = Mock(side_effect=port_errors)
        with patch.dict(preflight.__globals__, RUNTIME="docker", probe=probe, allocate_ports=allocate,
                        port_state=lambda p: "listening" if p in listening else "free"), \
             patch.dict(os.environ, ACCEPT_EULA=accept, MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS=timeout), \
             patch("shutil.which", side_effect=lambda tool: functions or tool != "func"), \
             patch("subprocess.run") as run, \
             patch("sys.stdout", new_callable=io.StringIO) as report:
            preflight()
            self.assertEqual(allocate.call_args_list, [call(()), call(runner["ASPIRE_EXTRA"])])
            run.assert_not_called()
            return report.getvalue()

    def test_release_checks_installed_stable_sdk_and_active_node_independently(self):
        ready = self.report(sdks="10.0.405 [/private-value]\n11.0.101 [/sdk]")
        self.assertIn("Release .NET SDK ready", ready)
        self.assertIn("Release Node.js ready", ready)
        self.assertNotIn("private-value", ready)
        for node, sdks in [(None, None), ("v26.1.0", "10.0.100-preview [/private-value]\n11.0.101 [/sdk]")]:
            blocked = self.report("Billing", accept="Y", node=node, sdks=sdks)
            self.assertIn("Release .NET SDK blocked", blocked)
            self.assertIn("Release Node.js blocked", blocked)
            self.assertIn("Isolated integration ready", blocked)
            self.assertNotIn("private-value", blocked)

    def test_active_consumers_block_shared_tests_but_allow_isolation(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory, "preflight.json")
            with patch.dict(os.environ, MINIBUS_VERIFICATION_REPORT=str(path)), runner["evidence"].run("preflight"):
                report = self.report("Billing", busy=[7071, 7072, 7073], accept="Y")
            entries = {entry["name"]: entry for entry in json.loads(path.read_text())["suites"]}
        outcomes = {name: entry["outcome"] for name, entry in entries.items()}
        self.assertIn("competing consumers on 7071, 7072", entries["ServiceBusEmulatorBillingWorkflowTests"]["reason"])
        self.assertIn("Stop sample consumers", report)
        self.assertIn("Isolated integration ready", report)
        self.assertIn("Isolated Aspire ready", report)
        self.assertEqual(outcomes["ServiceBusEmulatorBillingWorkflowTests"], "blocked")
        self.assertEqual(outcomes["Aspire"], "blocked")
        self.assertEqual(outcomes["Isolated integration"], "passed")
        self.assertEqual(outcomes["Isolated Aspire"], "passed")

    def test_aspire_can_use_podman_cli_without_integration_socket(self):
        preflight = runner["preflight"]
        probes = {("dotnet", "--list-sdks"): "10.0.405 [/sdk]", ("node", "--version"): "v24.0.0",
                  ("dotnet", "--version"): "10", ("podman", "info"): "ok", ("podman", "compose", "version"): "ok"}
        with patch.dict(preflight.__globals__, RUNTIME="podman", runtime_client=lambda: None,
                        probe=lambda *args: probes[args], port_state=lambda port: "free", allocate_ports=Mock()), \
             patch.dict(os.environ, ACCEPT_EULA="Y", MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS="180"), \
             patch("shutil.which", return_value="installed"), patch("sys.stdout", new_callable=io.StringIO) as report:
            preflight()
        self.assertIn("Isolated integration blocked - podman API", report.getvalue())
        self.assertIn("Isolated Aspire ready", report.getvalue())

    def test_isolated_modes_explain_only_their_own_blockers(self):
        report = self.report("Billing")
        for mode in ("Isolated integration", "Isolated Aspire"):
            self.assertIn(mode + " blocked - ACCEPT_EULA=Y", report)
        for settings, reason in ((dict(compose=False), "Compose"), (dict(timeout="0"), "MINIBUS_BILLING")):
            report = self.report(accept="Y", **settings)
            self.assertIn("Isolated integration blocked - " + reason, report)
            self.assertIn("Isolated Aspire ready", report)
        report = self.report(accept="Y", functions=False)
        self.assertIn("Isolated integration ready", report)
        self.assertIn("Isolated Aspire blocked - Functions", report)
        report = self.report(accept="Y", port_errors=(None, OSError("private-value")))
        self.assertIn("Isolated integration ready", report)
        self.assertIn("Isolated Aspire blocked - loopback ports", report)
        self.assertNotIn("private-value", report)

    def test_free_ports_allow_startup_only_with_acceptance_for_billing(self):
        self.assertIn("SqlServerIntegrationTests blocked", self.report())
        report = self.report(accept="Y")
        self.assertIn("Aspire launch ready", report)
        self.assertIn("ServiceBusEmulatorBillingWorkflowTests ready", report)

    def test_only_the_owner_can_reuse_a_healthy_stack(self):
        self.assertIn("SqlServerIntegrationTests blocked", self.report("Billing", compose=False))
        report = self.report("Billing")
        self.assertEqual(report.count("reusable by Billing"), 3)
        self.assertIn("Aspire launch blocked", report)
        for suites in runner["SUITES"].values():
            for suite in suites:
                self.assertIn(suite + " ready", report)
        report = self.report("Aspire", accept="Y")
        self.assertIn("Aspire launch ready", report)
        self.assertIn("SqlServerIntegrationTests blocked", report)

    def test_bad_health_stale_topology_or_wrong_binding_blocks_reuse(self):
        for fault in (dict(healthy=False), dict(topology=False), dict(wrong_port=True)):
            report = self.report("Billing", accept="Y", **fault)
            self.assertIn("unready", report)
            self.assertIn("SqlServerIntegrationTests blocked", report)

    def test_conflicts_affect_only_dependent_workflows(self):
        report = self.report(busy=[5300], accept="Y")
        self.assertIn("unverified listener", report)
        self.assertIn("Aspire launch blocked", report)
        self.assertIn("SqlServerIntegrationTests blocked", report)
        for port in runner["APP_PORTS"]:
            report = self.report("Billing", busy=[port])
            self.assertIn(f"Free port {port}", report)
            expected = "blocked" if port in (7071, 7072) else "ready"
            self.assertIn("SqlServerIntegrationTests " + expected, report)
            self.assertIn("Aspire launch blocked", self.report(busy=[port]))


class IsolatedRunnerTests(unittest.TestCase):
    ports = {target: 30000 + target for _, mappings in runner["SERVICES"].values()
             for target in mappings.values()}

    def setUp(self):
        main = runner["main"]
        self.main = main
        self.stack = runner["isolated_stack"]
        for context in (
            patch.dict(os.environ, ACCEPT_EULA="Y", MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS="10"),
            patch.dict(main.__globals__, allocate_ports=lambda: self.ports, isolated_ready=lambda *_: True,
                       run_command=lambda command, env, **kw: subprocess.run(command, env=env, **kw)),
            patch("sys.stdout", new_callable=io.StringIO),
        ):
            context.start()
            self.addCleanup(context.stop)

    def test_scoped_settings_and_cleanup(self):
        with patch("subprocess.run") as run:
            with self.stack() as env:
                self.assertEqual(env["MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS"], "false")
                self.assertNotIn("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING", env)
                self.assertIn(run.call_args.kwargs["env"]["MSSQL_SA_PASSWORD"], env["MINIBUS_ISOLATED_SQL"])
                self.assertEqual(env["MINIBUS_ISOLATED_SQL"], env["MINIBUS_SQLSERVER_TEST_CONNECTION_STRING"])
                self.assertIn("127.0.0.1,31433", env["MINIBUS_ISOLATED_SQL"])
                self.assertIn("localhost:35672", env["MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING"])
                for port in (40000, 40001, 40002):
                    self.assertIn(f":{port}/", env["MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING"])
            up, down = run.call_args_list
            project = up.kwargs["env"]["MINIBUS_ISOLATED_NAME"]
            self.assertTrue(project.startswith("minibus-test-"))
            self.assertEqual(up.args[0][2:4], ["-p", project])
            self.assertEqual(up.args[0][:6], down.args[0][:6])
            self.assertEqual(down.args[0][-2:], ["down", "--volumes"])
            self.assertEqual(up.kwargs["env"], down.kwargs["env"])
            for port in self.ports.values():
                self.assertIn(f"127.0.0.1:{port}", up.kwargs["env"].values())

    def test_overlapping_projects_teardown_in_their_own_scope(self):
        with patch("subprocess.run") as run:
            with self.stack(), self.stack():
                pass
            projects = [call.args[0][3] for call in run.call_args_list]
            self.assertNotEqual(projects[0], projects[1])
            self.assertEqual(projects, [projects[0], projects[1], projects[1], projects[0]])

    def test_startup_failure_and_test_failure_both_cleanup(self):
        for step in (0, 1):
            failure = subprocess.CalledProcessError(42, "failed")
            with patch("subprocess.run", side_effect=[None] * step + [failure, None]) as run:
                with self.assertRaises(subprocess.CalledProcessError) as raised:
                    self.main(isolated=True, solution=True)
                self.assertIs(raised.exception, failure)
                self.assertEqual(run.call_args.args[0][-2:], ["down", "--volumes"])

    def test_cancellation_cleans_up_and_restores_handlers(self):
        for sig in (signal.SIGINT, signal.SIGTERM):
            previous = signal.getsignal(sig)
            with patch("subprocess.run") as run, self.assertRaises(SystemExit) as raised:
                with self.stack():
                    os.kill(os.getpid(), sig)
            self.assertEqual(raised.exception.code, 128 + sig)
            self.assertEqual(signal.getsignal(sig), previous)
            self.assertEqual(run.call_args.args[0][-2:], ["down", "--volumes"])

    def test_missing_acceptance_and_timeout_prevent_tests(self):
        with patch("subprocess.run") as run:
            with patch.dict(os.environ, ACCEPT_EULA="N"), self.assertRaisesRegex(SystemExit, "ACCEPT_EULA"):
                self.main(isolated=True)
            run.assert_not_called()
            with patch.dict(self.main.__globals__, isolated_ready=lambda *_: False), \
                 patch("time.monotonic", side_effect=[0, 11]), self.assertRaisesRegex(SystemExit, "timed out"):
                self.main(isolated=True)
            self.assertEqual(run.call_count, 2)
            self.assertEqual(run.call_args.args[0][-2:], ["down", "--volumes"])

    def test_cleanup_failure_is_reported_without_hiding_test_failure(self):
        for fail_test in (True, False):
            with patch("subprocess.run", side_effect=[None, subprocess.CalledProcessError(1, "down")]), \
                 patch("sys.stderr", new_callable=io.StringIO) as errors:
                expected = ValueError if fail_test else subprocess.CalledProcessError
                with self.assertRaises(expected):
                    with self.stack():
                        if fail_test:
                            raise ValueError("test failed")
                self.assertIn("Cleanup failed", errors.getvalue())

    def test_interrupted_child_group_is_stopped(self):
        with patch("subprocess.Popen") as popen, patch("os.killpg") as kill:
            child = popen.return_value.__enter__.return_value
            child.wait.side_effect = [SystemExit(143), 0]
            with self.assertRaises(SystemExit):
                runner["run_command"](["dotnet", "test"], {})
            kill.assert_called_once_with(child.pid, signal.SIGTERM)

    def test_remapped_amqp_still_requires_topology(self):
        def output(*args):
            if args[0] == "inspect" and "Config.Image" in args[2]:
                return ('mcr.microsoft.com/azure-messaging/servicebus-emulator:latest true '
                        '{"5672/tcp":[{"HostIp":"127.0.0.1","HostPort":"35672"}]}')
            return ""

        self.assertFalse(runner["service_ready"]("private", "azure-messaging/servicebus-emulator",
                                                 {35672: 5672}, {35672: "listening"}, output))


class IntegrationRunnerTests(unittest.TestCase):
    def test_offline_filter_excludes_only_infrastructure_and_live_cases(self):
        # CI needs just the filter, even when no container client is installed.
        script = Path(__file__).with_name("run-integration.py")
        output = subprocess.check_output([sys.executable, str(script), "--offline-filter"],
                                         env=dict(os.environ, PATH=""), text=True)
        exclusions = output.strip().split("&")
        expected = ["Category!=LiveAzureServiceBus"]
        for project, suites in runner["SUITES"].items():
            expected.extend(f"FullyQualifiedName!~{project}.{suite}." for suite in suites)
        self.assertCountEqual(exclusions, expected)

    def test_full_solution_is_serial_and_unfiltered_and_requires_local_cases(self):
        main = runner["main"]
        with tempfile.TemporaryDirectory() as directory, patch("subprocess.run") as run, \
             patch.dict(main.__globals__, ensure_stack=lambda: None,
                        SUITES={directory: {"Cases": "Cases.cs"}}):
            project = Path(directory)
            (project / "Cases.cs").write_text("[SqlServerFact] public Task Local() {}")
            with self.assertRaisesRegex(SystemExit, "Missing required tests"):
                main(solution=True)
            run.assert_called_once()
            command = run.call_args.args[0]
            self.assertEqual(command[:4], ["dotnet", "test", "MiniBus.sln", "-m:1"])
            self.assertNotIn("--filter", command)
            self.assertTrue(run.call_args.kwargs["check"])

            def write_reports(args, **kwargs):
                results = Path(args[args.index("--results-directory") + 1])
                (results / "live.trx").write_text('<TestRun><UnitTestResult testName="Live" outcome="NotExecuted"/></TestRun>')
                (results / "local.trx").write_text(
                    f'<TestRun><UnitTestResult testName="{project.name}.Cases.Local" outcome="{outcome}"/></TestRun>')

            run.side_effect = write_reports
            outcome = "NotExecuted"
            with self.assertRaisesRegex(SystemExit, "Cases.Local"):
                main(solution=True)
            outcome = "Passed"
            main(solution=True)

    def test_docker_starts_compose_and_checks_current_start_before_testing(self):
        ensure = runner["ensure_stack"]
        started = "2026-01-02T03:04:05.123456789Z"
        logs = "User defined entities created for SB Emulator\nEmulator Service is Successfully Up!"
        with patch.dict(ensure.__globals__, RUNTIME="docker"), \
             patch.dict(os.environ, ACCEPT_EULA="Y"), \
             patch("subprocess.run") as run, patch("socket.create_connection") as connect:
            run.side_effect = [subprocess.CompletedProcess([], code, stdout=output) for code, output in (
                (1, ""), (0, ""), (0, "true\ntrue\ntrue"), (0, started), (0, logs))]
            ensure()
            commands = [call.args[0] for call in run.call_args_list]
            self.assertEqual(commands[1][:5], ["docker", "compose", "-f", runner["COMPOSE"], "up"])
            self.assertIn("{{.State.StartedAt}}", commands[3])
            self.assertEqual(commands[4], ["docker", "logs", "--since", started, runner["EMULATOR"]])
            self.assertEqual([call.args[0][1] for call in connect.call_args_list], [5672, 14333, 10000])

    def test_docker_unavailable_fails_before_compose_or_tests(self):
        with tempfile.TemporaryDirectory() as directory:
            docker = Path(directory) / "docker"
            docker.write_text('#!/bin/sh\n[ "$1" = info ] && exit 42\nexit 1\n')
            docker.chmod(0o755)
            script = Path(__file__).with_name("test-integration.sh")
            result = subprocess.run([str(script)], env=dict(os.environ,
                MINIBUS_CONTAINER_RUNTIME="docker", PATH=directory + os.pathsep + os.environ["PATH"]))
            self.assertEqual(result.returncode, 42)

    def test_timeout_does_not_run_tests(self):
        main = runner["main"]
        with patch.dict(main.__globals__, running=lambda: True, ready=lambda: False), \
             patch("time.monotonic", side_effect=[0, 181]), \
             patch.dict(os.environ, MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS="180"), \
             patch("subprocess.run") as run:
            with self.assertRaisesRegex(SystemExit, "timed out"):
                main()
            run.assert_not_called()

    def test_start_requires_acceptance(self):
        ensure = runner["ensure_stack"]
        with patch.dict(ensure.__globals__, running=lambda: False), patch.dict(os.environ, ACCEPT_EULA="N"):
            with self.assertRaisesRegex(SystemExit, "ACCEPT_EULA"):
                ensure()

    def test_rejects_missing_partial_and_skipped_reports(self):
        with tempfile.TemporaryDirectory() as directory:
            project = Path(directory) / "Sample"
            project.mkdir()
            (project / "Cases.cs").write_text("[SqlServerFact] public Task A() {}\n[SqlServerFact] public async Task B() {}")
            report = project / "results.trx"

            def verify():
                runner["verify"](project, {"Cases": "Cases.cs"}, report)

            with self.assertRaisesRegex(SystemExit, "Missing test report"):
                verify()
            first = '<UnitTestResult testName="Sample.Cases.A" outcome="Passed"/>'
            for outcome in ("Missing", "NotExecuted", "Failed", "Passed"):
                second = '' if outcome == "Missing" else f'<UnitTestResult testName="Sample.Cases.B" outcome="{outcome}"/>'
                report.write_text(f'<TestRun xmlns="urn:trx"><Results>{first}{second}</Results></TestRun>')
                if outcome == "Passed":
                    verify()
                else:
                    with self.assertRaises(SystemExit):
                        verify()


if __name__ == "__main__":
    unittest.main()
