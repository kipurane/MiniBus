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
    def test_windows_runtime_defaults_to_podman_and_respects_docker(self):
        script = str(Path(__file__).with_name("run-integration.py"))
        for setting, expected in ((None, "podman"), ("", "podman"), ("docker", "docker")):
            with self.subTest(setting=setting), patch.dict(os.environ):
                if setting is None:
                    os.environ.pop("MINIBUS_CONTAINER_RUNTIME", None)
                else:
                    os.environ["MINIBUS_CONTAINER_RUNTIME"] = setting
                with patch("os.name", "nt"), patch("sys.platform", "win32"), patch("shutil.which", return_value="installed"):
                    windows = runpy.run_path(script)
                    self.assertEqual(windows["runtime_client"](), [expected])

    def test_windows_shared_tests_replace_inherited_docker_host_with_podman_pipe(self):
        main = runner["main"]
        tests = Mock()
        probe = Mock(return_value=r"\\.\pipe\podman-machine-default")
        with patch("sys.platform", "win32"), patch.dict(os.environ, DOCKER_HOST="tcp://external:2375",
                                                       MSSQL_SA_PASSWORD="test"), \
                patch.dict(main.__globals__, RUNTIME="podman", probe=probe, ensure_stack=Mock(), test_projects=tests):
            main(solution=True)
            self.assertEqual(tests.call_args.args[2]["DOCKER_HOST"], "npipe:////./pipe/podman-machine-default")
            self.assertEqual(os.environ["DOCKER_HOST"], "tcp://external:2375")

    def test_windows_missing_podman_pipe_blocks_only_shared_tests(self):
        main = runner["main"]
        for pipe in (None, "", "invalid"):
            def probe(*args):
                return pipe if args[1] == "machine" else "ok"

            start = Mock()
            with self.subTest(pipe=pipe), patch("sys.platform", "win32"), patch("shutil.which", return_value="installed"), \
                    patch.dict(os.environ, MSSQL_SA_PASSWORD="test", ACCEPT_EULA="Y", MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS="180"), \
                    patch.dict(main.__globals__, RUNTIME="podman", probe=probe, ensure_stack=start, allocate_ports=Mock(),
                               port_state=lambda port: "free", test_projects=Mock()), \
                    patch("sys.stdout", new_callable=io.StringIO) as report:
                runner["preflight"]()
                self.assertIn("Local integration (shared Billing prerequisite) blocked", report.getvalue())
                self.assertIn("Isolated integration ready", report.getvalue())
                self.assertIn("Isolated Aspire ready", report.getvalue())
                with self.assertRaisesRegex(SystemExit, "Podman machine pipe"):
                    main()
                start.assert_not_called()

    def test_default_preflight_blocks_missing_podman(self):
        env = dict(os.environ, PATH="")
        env.pop("MINIBUS_CONTAINER_RUNTIME", None)
        result = subprocess.run([sys.executable, str(Path(__file__).with_name("run-integration.py")), "--preflight"],
                                env=env, text=True, capture_output=True, check=True)
        self.assertIn("podman blocked", result.stdout)
        self.assertIn("Isolated integration blocked", result.stdout)
        self.assertIn("Isolated Aspire blocked", result.stdout)

    @unittest.skipIf(os.name == "nt", "Unix wrapper")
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
               compose=True, functions=True, timeout="180", port_errors=(None, None)):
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
             patch.dict(os.environ, ACCEPT_EULA=accept, MSSQL_SA_PASSWORD="test", MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS=timeout), \
             patch("shutil.which", side_effect=lambda tool: functions or tool != "func"), \
             patch("subprocess.run") as run, \
             patch("sys.stdout", new_callable=io.StringIO) as report:
            preflight()
            self.assertEqual(allocate.call_args_list, [call(()), call(runner["ASPIRE_EXTRA"])])
            run.assert_not_called()
            return report.getvalue()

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
        probes = {("dotnet", "--version"): "10", ("podman", "info"): "ok", ("podman", "compose", "version"): "ok"}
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

        def allocate(*, services):
            return {target: self.ports[target] for _, mappings in services.values() for target in mappings.values()}

        for context in (
            patch.dict(os.environ, ACCEPT_EULA="Y", MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS="10"),
            patch.dict(main.__globals__, allocate_ports=allocate, isolated_ready=lambda *_: True,
                       run_command=lambda command, env, **kw: subprocess.run(command, env=env, **kw)),
            patch("sys.stdout", new_callable=io.StringIO),
        ):
            context.start()
            self.addCleanup(context.stop)

    def test_delivery_benchmark_failure_propagates_after_isolated_cleanup(self):
        self.check_benchmark_failure("raise SystemExit(7)", subprocess.CalledProcessError)

    def test_delivery_benchmark_timeout_propagates_after_isolated_cleanup(self):
        self.check_benchmark_failure("import time; time.sleep(60)", subprocess.TimeoutExpired)

    def check_benchmark_failure(self, code, error):
        import benchmark_delivery

        def run_child(args, env, timeout):
            if args[1] == "run":
                runner["run_command"]([sys.executable, "-c", code], env, 0.3 if error is subprocess.TimeoutExpired else timeout)

        command = Mock(side_effect=run_child)
        with patch("runpy.run_path", return_value=dict(runner, configure_local=Mock(), run_command=command)), \
                patch("os.chdir"), patch("subprocess.run") as compose:
            with self.assertRaises(error) as failure:
                benchmark_delivery.main()
        if error is subprocess.CalledProcessError:
            self.assertEqual(failure.exception.returncode, 7)
        build, benchmark = command.call_args_list
        self.assertEqual(build.args[0][:2], ["dotnet", "build"])
        self.assertEqual(benchmark.args[0][:2], ["dotnet", "run"])
        self.assertIn("127.0.0.1,31433", benchmark.args[1]["MINIBUS_ISOLATED_SQL"])
        self.assertIn("localhost:35672", benchmark.args[1]["MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING"])
        self.assertGreater(benchmark.kwargs["timeout"], 0)
        up, down = compose.call_args_list
        self.assertEqual(up.args[0][:6], down.args[0][:6])
        self.assertEqual(down.args[0][-2:], ["down", "--volumes"])

    def test_scoped_settings_and_cleanup(self):
        with patch("subprocess.run") as run:
            with self.stack() as env:
                self.assertEqual(env["MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS"], "false")
                self.assertNotIn("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING", env)
                self.assertIn(run.call_args.kwargs["env"]["MSSQL_SA_PASSWORD"], env["MINIBUS_ISOLATED_SQL"])
                self.assertEqual(env["MINIBUS_ISOLATED_SQL"], env["MINIBUS_SQLSERVER_TEST_CONNECTION_STRING"])
                self.assertIn("127.0.0.1,31433", env["MINIBUS_ISOLATED_SQL"])
                self.assertIn("localhost:35672", env["MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING"])
                self.assertEqual(env["MINIBUS_PORT_5300"], "35300")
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
                self.assertIn(str(port), up.kwargs["env"].values())

    def test_sql_starts_only_mssql_and_cleans_up_on_test_failure(self):
        tests = Mock(side_effect=RuntimeError("test failed"))
        with patch.dict(os.environ, clear=True, ACCEPT_EULA="Y",
                        MINIBUS_SQLSERVER_TEST_CONNECTION_STRING="external",
                        MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING="external",
                        MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING="external",
                        MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING="external"), \
                patch.dict(self.main.__globals__, runtime_client=lambda: ["docker"], test_projects=tests,
                           isolated_ready=runner["isolated_ready"], port_state=Mock(return_value="listening"),
                           service_ready=Mock(return_value=True)), \
                patch("shutil.which", return_value="installed"), patch("subprocess.run") as run:
            runner["configure_local"]()
            run.reset_mock()
            with self.assertRaisesRegex(RuntimeError, "test failed"):
                self.main(sql=True, match="Cleanup_")
            ready = self.main.__globals__["service_ready"]
            self.assertEqual(ready.call_count, 1)
            self.assertEqual(ready.call_args.args[1:3], ("mssql/server", {31433: 1433}))
        up, down = run.call_args_list
        self.assertEqual(up.args[0][5], "eng/compose.sql.yaml")
        self.assertEqual(up.args[0][:6], down.args[0][:6])
        self.assertEqual(down.args[0][-2:], ["down", "--volumes"])
        env = tests.call_args.args[2]
        self.assertTrue("127.0.0.1,31433" in env["MINIBUS_SQLSERVER_TEST_CONNECTION_STRING"])
        self.assertFalse("MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING" in env)
        self.assertFalse("MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING" in env)
        self.assertFalse("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING" in env)

    def test_sql_rejects_empty_unknown_and_filter_expressions_before_startup(self):
        with patch("subprocess.run") as run:
            for match in ("", " ", "NoSuchMiniBusTest", "Cleanup_|Name~Other"):
                with self.subTest(match=match), self.assertRaises(SystemExit):
                    self.main(sql=True, match=match)
            run.assert_not_called()

    def test_sql_selects_three_fixtures_without_shared_services(self):
        tests = Mock()
        with patch("subprocess.run"), patch.dict(self.main.__globals__, test_projects=tests):
            self.main(sql=True)
        self.assertEqual([suite for invocation in tests.call_args_list
                          for suites in invocation.args[0].values() for suite in suites],
                         ["SqlBackedReferenceSolutionAcceptanceTests", "SqlServerIntegrationTests",
                          "SqlMiniBusToolingReaderIntegrationTests"])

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
                    signal.getsignal(sig)(sig, None)
            self.assertEqual(raised.exception.code, 128 + sig)
            self.assertEqual(signal.getsignal(sig), previous)
            self.assertEqual(run.call_args.args[0][-2:], ["down", "--volumes"])

    def test_desktop_rejects_wrong_engine_or_unready_billing_before_start(self):
        for engine, snapshot in (("windows Docker Desktop", None), ("linux Docker Engine", None),
                                 ("linux Docker Desktop", None), ("linux Docker Desktop", "a\nb\nc")):
            with patch.dict(self.main.__globals__, RUNTIME="docker", probe=Mock(side_effect=[engine, snapshot]),
                            service_ready=lambda *_: False, port_state=lambda _: "free"), patch("subprocess.run") as run:
                with self.assertRaises(OSError):
                    self.main(isolated=True, verify_desktop=True)
                run.assert_not_called()

    def test_desktop_checks_project_resources_and_shared_restarts_after_down(self):
        engine = "linux Docker Desktop"
        before = "a 1\nb 2\nc 3"
        for failure, value in ((None, None), ("container", "stopped"), ("network", "leftover"),
                               ("volume", "leftover"), ("network", None), ("inspect", "a 1\nb 4\nc 3"),
                               ("inspect", None)):
            def desktop_probe(runtime, command, *args):
                if run.called:
                    self.assertEqual(run.call_args.args[0][-2:], ["down", "--volumes"])
                    if command == failure:
                        return value
                return {"info": engine, "inspect": before}.get(command, "")

            probe = Mock(side_effect=desktop_probe)
            with self.subTest(failure=failure, value=value), patch("subprocess.run") as run, \
                    patch.dict(self.main.__globals__, RUNTIME="docker", probe=probe, service_ready=lambda *_: True,
                               port_state=lambda _: "listening"):
                if failure:
                    with self.assertRaises(OSError), self.stack(True):
                        pass
                else:
                    with self.stack(True):
                        self.assertEqual(probe.call_count, 2)
                    project = run.call_args.args[0][3]
                    label = "label=com.docker.compose.project=" + project
                    self.assertEqual(probe.call_args_list[2:5], [
                        call("docker", "container", "ls", "-aq", "--filter", label),
                        call("docker", "network", "ls", "-q", "--filter", label),
                        call("docker", "volume", "ls", "-q", "--filter", label)])
                    self.assertEqual(probe.call_count, 7)
                self.assertEqual(run.call_args.args[0][-2:], ["down", "--volumes"])

    def test_desktop_rechecks_readiness_and_preserves_primary_failure(self):
        for primary in (None, ValueError("primary")):
            down = False

            def docker(command, **kwargs):
                nonlocal down
                if command[1] == "compose":
                    down = command[-2:] == ["down", "--volumes"]
                    return
                if command[1] == "info":
                    output = b"linux Docker Desktop"
                elif command[1] == "inspect" and ".Id" in command[3]:
                    output = b"a 1\nb 2\nc 3"
                elif command[1] == "logs":
                    self.assertFalse(kwargs.get("text"))
                    output = (b"\xff" if down else
                              b"User defined entities created for SB Emulator. Emulator Service is Successfully Up!")
                else:
                    output = b""
                return subprocess.CompletedProcess(command, 0, stdout=output)

            def readiness(name, image, ports, states, output):
                if name != runner["EMULATOR"]:
                    return True
                return "Successfully Up!" in output("logs", name)

            with tempfile.TemporaryDirectory() as directory, patch("subprocess.run", side_effect=docker), \
                    patch.dict(self.main.__globals__, RUNTIME="docker", test_projects=Mock(side_effect=primary),
                               port_state=lambda _: "listening", service_ready=readiness):
                report = Path(directory) / "report.json"
                expected = ValueError if primary else OSError
                with self.assertRaisesRegex(expected, "primary" if primary else "unavailable"), \
                        runner["evidence"].run("integration", target=report):
                    self.main(isolated=True, verify_desktop=True)
                self.assertTrue(down)
                self.assertEqual(json.loads(report.read_text())["cleanup"]["outcome"], "failed")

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

    @unittest.skipIf(os.name == "nt", "POSIX process groups")
    def test_interrupted_child_group_is_stopped(self):
        with patch("subprocess.Popen") as popen, patch("os.killpg") as kill:
            child = popen.return_value.__enter__.return_value
            child.poll.return_value = None
            child.wait.side_effect = [SystemExit(143), 0, 0]
            with self.assertRaises(SystemExit):
                runner["run_command"](["dotnet", "test"], {})
            self.assertEqual(kill.call_args_list, [call(child.pid, signal.SIGTERM), call(child.pid, signal.SIGKILL)])

    def test_remapped_amqp_still_requires_topology(self):
        def output(*args):
            if args[0] == "inspect" and "Config.Image" in args[2]:
                return ('mcr.microsoft.com/azure-messaging/servicebus-emulator:latest true '
                        '{"5672/tcp":[{"HostIp":"127.0.0.1","HostPort":"35672"}]}')
            return ""

        self.assertFalse(runner["service_ready"]("private", "azure-messaging/servicebus-emulator",
                                                 {35672: 5672}, {35672: "listening"}, output))


class IntegrationRunnerTests(unittest.TestCase):
    def test_compose_uses_private_ports_and_stack_credentials(self):
        from billing_credentials import local_password
        compose = (Path(__file__).resolve().parents[1] / runner["COMPOSE"]).read_text()
        ports = [line.strip() for line in compose.splitlines() if "MINIBUS_" in line and "PORT" in line]
        self.assertEqual(len(ports), 6)
        self.assertTrue(all(line.startswith('- "127.0.0.1:') for line in ports))
        self.assertEqual(compose.count("${MSSQL_SA_PASSWORD:?"), 2)
        with tempfile.TemporaryDirectory() as root, patch.dict(os.environ, MSSQL_SA_PASSWORD=""):
            first = Path(root) / "first"
            if os.name == "nt":
                with self.assertRaisesRegex(SystemExit, "MSSQL_SA_PASSWORD"):
                    local_password(first)
                self.assertFalse(first.exists())
                with patch.dict(os.environ, MSSQL_SA_PASSWORD="test"):
                    self.assertEqual(local_password(first), "test")
                return
            password = local_password(first)
            self.assertTrue(password == local_password(first))
            self.assertTrue(password != local_password(Path(root) / "second"))
            self.assertEqual((first / ".billing-password").stat().st_mode & 0o077, 0)


    def test_local_setup_checks_docker_and_discards_external_settings(self):
        configure = runner["configure_local"]
        targets = {f"MINIBUS_{key}": "external" for key in (
            "SERVICEBUS_EMULATOR_CONNECTION_STRING", "AZURE_SERVICEBUS_CONNECTION_STRING",
            "SQLSERVER_TEST_CONNECTION_STRING", "AZURE_STORAGE_TEST_CONNECTION_STRING",
            "ISOLATED_NAME", "ISOLATED_SQL", "PORT_5672", "PORT_5300", "PORT_10000",
            "PORT_10001", "PORT_10002")}
        with patch.dict(configure.__globals__, RUNTIME="docker"), patch.dict(os.environ, targets), \
                patch("shutil.which", return_value="installed"), patch("subprocess.run") as run:
            configure()
            self.assertEqual([c.args[0] for c in run.call_args_list],
                             [["docker", "info"], ["docker", "compose", "version"]])
            self.assertFalse(targets.keys() & os.environ.keys())
            self.assertEqual(os.environ["MINIBUS_BILLING_SQL_PORT"], "14333")
            self.assertEqual(os.environ["MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS"], "false")

    def test_process_tree_shutdown_preserves_unrelated_process(self):
        # Stand in for Compose so the real isolated runner can fail both startup and teardown.
        sleeper = [sys.executable, "-c", "import time; time.sleep(30)"]
        with tempfile.TemporaryDirectory(prefix="owned child ") as directory, subprocess.Popen(sleeper) as other:
            try:
                root = Path(directory)
                (root / "compose").write_text("""
import signal, socket, subprocess, sys, time
from pathlib import Path
if "up" in sys.argv:
    subprocess.run([sys.executable, "resistant child.py"])
else:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", int(Path("ready").read_text())))
    print("port released before teardown", flush=True)
    sys.exit(42)
""")
                (root / "resistant child.py").write_text("""
import signal, socket, time
from pathlib import Path
signal.signal(signal.SIGTERM, signal.SIG_IGN)
with socket.socket() as sock:
    sock.bind(("127.0.0.1", 0))
    Path("ready").write_text(str(sock.getsockname()[1]))
    time.sleep(30)
""")
                driver = """
import os, runpy, signal, subprocess, sys, time
from pathlib import Path
sys.path.insert(0, sys.argv[1])
runner = runpy.run_path(str(Path(sys.argv[1]) / "run-integration.py"))
main = runner["main"]
wait = runner["wait_owned"]
def interrupt(process, timeout):
    deadline = time.monotonic() + 6
    while not Path("ready").exists() and time.monotonic() < deadline:
        time.sleep(.05)
    if sys.argv[2] == "cancel":
        signal.raise_signal(signal.SIGINT)
    return wait(process, .1)
main.__globals__.update(RUNTIME=sys.executable, wait_owned=interrupt)
with runner["evidence"].run("integration"):
    try:
        main(isolated=True)
    except subprocess.TimeoutExpired:
        sys.exit(124)
"""
                for mode, code in (("cancel", 130), ("timeout", 124)):
                    with self.subTest(mode=mode):
                        (root / "ready").unlink(missing_ok=True)
                        report = root / (mode + ".json")
                        env = dict(os.environ, ACCEPT_EULA="Y", MINIBUS_VERIFICATION_REPORT=str(report),
                                   MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS="10")
                        result = subprocess.run([sys.executable, "-c", driver, Path(__file__).resolve().parent, mode],
                                                env=env, cwd=root, capture_output=True, timeout=15)
                        self.assertEqual(result.returncode, code, result.stderr)
                        self.assertIn(b"port released before teardown", result.stdout)
                        self.assertIn(b"Cleanup failed", result.stderr)
                        self.assertEqual(json.loads(report.read_text())["cleanup"]["outcome"], "failed")
                        self.assertIsNone(other.poll())
            finally:
                other.terminate()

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

    def test_command_without_custom_environment_checks_exit_status(self):
        with patch("subprocess.run") as run:
            runner["run_command"](["dotnet", "test"], None)
            run.assert_called_once_with(["dotnet", "test"], check=True)

    def test_full_solution_is_serial_and_unfiltered_and_requires_local_cases(self):
        main = runner["main"]
        run = Mock()
        with tempfile.TemporaryDirectory() as directory, patch.dict(os.environ, MSSQL_SA_PASSWORD="test"), \
             patch.dict(main.__globals__, run_command=run, ensure_stack=lambda: None,
                        windows_podman_host=lambda: "npipe:////./pipe/test",
                        SUITES={directory: {"Cases": "Cases.cs"}}):
            project = Path(directory)
            (project / "Cases.cs").write_text("[SqlServerFact] public Task Local() {}")
            with self.assertRaisesRegex(SystemExit, "Missing required tests"):
                main(solution=True)
            run.assert_called_once()
            command = run.call_args.args[0]
            self.assertEqual(command[:4], ["dotnet", "test", "MiniBus.sln", "-m:1"])
            self.assertNotIn("--filter", command)

            def write_reports(args, env):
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
            self.assertEqual([call.args[0][1] for call in connect.call_args_list], [5672, 5300, 14333, 10000])

    @unittest.skipIf(os.name == "nt", "Unix wrapper")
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
        run = Mock()
        with patch.dict(main.__globals__, run_command=run, running=lambda: True, ready=lambda: False,
                        windows_podman_host=lambda: "npipe:////./pipe/test"), \
             patch("time.monotonic", side_effect=[0, 181]), \
             patch.dict(os.environ, MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS="180", MSSQL_SA_PASSWORD="test"):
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
