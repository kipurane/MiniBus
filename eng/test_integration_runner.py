"""Offline regression checks for the local integration command."""

import os
import runpy
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

runner = runpy.run_path(str(Path(__file__).with_name("run-integration.py")))


class IntegrationRunnerTests(unittest.TestCase):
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
