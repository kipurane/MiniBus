"""Offline checks for report contents, command boundaries and cleanup precedence."""

import json
import os
import runpy
import subprocess
import sys
import tempfile
import time
import unittest
from contextlib import nullcontext
from pathlib import Path
from unittest.mock import Mock, patch

import verify_aspire
from verification_report import report, temporary_workspace

ENG = Path(__file__).resolve().parent
runner = runpy.run_path(str(ENG / "run-integration.py"))


class VerificationReportTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name) / "report.json"
        env = patch.dict(os.environ, MINIBUS_VERIFICATION_REPORT=str(self.path), ACCEPT_EULA="N")
        env.start()
        self.addCleanup(env.stop)

    def read(self, outcome):
        raw = self.path.read_text()
        self.assertNotIn("SECRET", raw)
        data = json.loads(raw)
        self.assertEqual(data["schemaVersion"], 1)
        self.assertEqual(data["outcome"], outcome)
        self.assertGreaterEqual(data["durationSeconds"], 0)
        self.cleanup = data["cleanup"]["outcome"]
        self.suites = {row["name"]: row for row in data["suites"]}
        return data

    def test_preflight_reports_blockers_without_failing(self):
        with patch.dict(os.environ, PATH=""):
            subprocess.run([sys.executable, ENG / "run-integration.py", "--preflight"], check=True,
                           stdout=subprocess.PIPE)
        self.read("blocked")
        self.assertEqual(self.suites["Functions"]["outcome"], "blocked")
        self.assertEqual(self.suites["LiveAzureServiceBus"]["outcome"], "excluded")
        self.assertEqual(self.cleanup, "not_required")

    @unittest.skipIf(os.name == "nt", "Unix wrapper")
    def test_shell_failure_preserves_exit_code(self):
        docker = self.path.with_name("docker")
        docker.write_text("#!/bin/sh\necho SECRET\nexit 42\n")
        docker.chmod(0o755)
        with patch.dict(os.environ, MINIBUS_CONTAINER_RUNTIME="docker",
                        PATH=str(self.path.parent) + os.pathsep + os.environ["PATH"]):
            result = subprocess.run([ENG / "test-integration.sh", "--solution"])
        self.assertEqual(result.returncode, 42)
        self.assertEqual(self.read("blocked")["command"], "solution")

    def run_tests(self, outcome, solution=False, fail=False):
        main = runner["main"]
        project = "MiniBus.AcceptanceTests"
        suite = "ServiceBusEmulatorBillingWorkflowTests"
        selected = {project: {suite: runner["SUITES"][project][suite]}}
        names = runner["expected_cases"](Path("tests") / project, suite, selected[project][suite])

        def run(command, env):
            directory = Path(command[command.index("--results-directory") + 1])
            rows = [f'<UnitTestResult testName="{name}" outcome="Passed" duration="00:00:00.25"/>'
                    for name in sorted(names)]
            if outcome == "missing":
                rows.pop()
            else:
                rows[0] = rows[0].replace("Passed", outcome)
            if solution:
                rows.append('<UnitTestResult testName="MiniBus.Core.Tests.SECRET" outcome="Passed"/>')
                rows.append('<UnitTestResult testName="MiniBus.AzureServiceBus.IntegrationTests.'
                            'LiveProcessingIntegrationTests.SECRET" outcome="NotExecuted"/>')
            (directory / (project + ".trx")).write_text('<TestRun xmlns="urn:trx">' + "".join(rows) + '</TestRun>')
            if fail:
                raise subprocess.CalledProcessError(1, "SECRET")

        with patch("billing_credentials.local_password", return_value="test"), \
                patch.dict(main.__globals__, SUITES=selected, ensure_stack=lambda: None, run_command=run,
                           windows_podman_host=lambda: "npipe:////./pipe/test"), \
                report.run("solution" if solution else "integration"):
            main(solution=solution)

    @unittest.skipIf(os.name == "nt", "POSIX signals and executable scripts")
    def test_sql_child_failure_and_cancellation_clean_up_the_same_project(self):
        directory = self.path.parent
        docker = directory / "docker"
        docker.write_text("""#!/bin/sh
case "$*" in
    *" up "*)
        echo "$3" > "$WORK/started"
        if [ "$WAIT" = 1 ]; then exec sleep 30; fi
        exit 42 ;;
    *" down "*) echo "$3" > "$WORK/cleaned" ;;
esac
exit 0
""")
        docker.chmod(0o755)
        for wait in ("0", "1"):
            with self.subTest(wait=wait):
                work = directory / wait
                work.mkdir()
                self.path = work / "report.json"
                env = dict(os.environ, MINIBUS_CONTAINER_RUNTIME="docker", ACCEPT_EULA="Y",
                           MINIBUS_VERIFICATION_REPORT=str(self.path), WORK=str(work), WAIT=wait,
                           PATH=str(directory) + os.pathsep + os.environ["PATH"])
                with subprocess.Popen([sys.executable, ENG / "verify.py", "sql"], env=env,
                                      stdout=subprocess.DEVNULL) as child:
                    if wait == "1":
                        deadline = time.monotonic() + 10
                        while not (work / "started").exists() and child.poll() is None and time.monotonic() < deadline:
                            time.sleep(.02)
                        child.terminate()
                    self.assertEqual(child.wait(timeout=10), 143 if wait == "1" else 42)
                project = (work / "started").read_text().strip()
                self.assertTrue(project.startswith("minibus-test-"))
                self.assertEqual(project, (work / "cleaned").read_text().strip())
                self.read("failed" if wait == "1" else "blocked")
                self.assertEqual(self.cleanup, "passed")

    def test_sql_filter_checks_exact_cases_and_reports_exclusions(self):
        main = runner["main"]
        project = "MiniBus.Tooling.Sql.Tests"
        suite = "SqlMiniBusToolingReaderIntegrationTests"
        case = f"{project}.{suite}.ExactKeys_InboxCursorVisitsEachPaddedKeyOnce"

        def run(command, env):
            self.assertEqual(command[command.index("--filter") + 1], "FullyQualifiedName=" + case)
            directory = Path(command[command.index("--results-directory") + 1])
            row = f'<UnitTestResult testName="{case}" outcome="{outcome}"/>'
            if outcome == "missing":
                row = ""
            (directory / (project + ".trx")).write_text("<TestRun>" + row + "</TestRun>")

        for outcome in ("Passed", "NotExecuted", "missing", "Failed"):
            with self.subTest(outcome=outcome), patch.dict(main.__globals__, run_command=run,
                    isolated_stack=lambda *args, **kwargs: nullcontext({})):
                def check():
                    with report.run("sql"):
                        main(sql=True, match="inboxcursorvisitseach")
                if outcome == "Passed":
                    check()
                    self.read("passed")
                else:
                    with self.assertRaises(SystemExit):
                        check()
                    self.read("failed")
                self.assertEqual(self.suites[suite]["counts"]["skipped"], int(outcome == "NotExecuted"))
                for excluded in ("ServiceBusEmulatorBillingWorkflowTests", "SqlServerIntegrationTests",
                                 "AzureStoragePayloadStoreIntegrationTests", "LiveAzureServiceBus"):
                    self.assertEqual(self.suites[excluded]["outcome"], "excluded")

    def test_solution_counts_and_timing(self):
        self.run_tests("Passed", solution=True)
        self.read("passed")
        suite = self.suites["ServiceBusEmulatorBillingWorkflowTests"]
        self.assertGreater(suite["counts"]["passed"], 0)
        self.assertEqual(suite["durationSeconds"], suite["counts"]["passed"] / 4)
        self.assertEqual(self.suites["MiniBus.Core.Tests"]["counts"]["passed"], 1)
        self.assertEqual(self.suites["LiveAzureServiceBus"]["outcome"], "skipped")
        self.assertEqual(self.suites["LiveAzureServiceBus"]["counts"]["skipped"], 1)

    def test_required_skips_and_missing_results_fail(self):
        for outcome in ("NotExecuted", "missing"):
            with self.assertRaises(SystemExit):
                self.run_tests(outcome)
            self.read("failed")
            suite = self.suites["ServiceBusEmulatorBillingWorkflowTests"]
            self.assertEqual(suite["outcome"], "failed")
            self.assertEqual(suite["counts"]["skipped"], int(outcome == "NotExecuted"))
            self.assertEqual(self.suites["Other tests"]["outcome"], "excluded")

    def test_failure_retains_partial_counts(self):
        with self.assertRaises(subprocess.CalledProcessError):
            self.run_tests("Failed", fail=True)
        self.read("failed")
        self.assertEqual(self.suites["ServiceBusEmulatorBillingWorkflowTests"]["counts"]["failed"], 1)

    def test_isolated_startup_and_teardown_failures_are_independent(self):
        main = runner["main"]
        failure = subprocess.CalledProcessError(42, "SECRET")
        for cleanup_error in (None, OSError("SECRET")):
            with patch.dict(os.environ, ACCEPT_EULA="Y"), \
                    patch.dict(main.__globals__, allocate_ports=lambda **kw: {}, run_command=Mock(side_effect=failure)), \
                    patch("subprocess.run", side_effect=cleanup_error), \
                    self.assertRaises(subprocess.CalledProcessError) as caught, report.run("integration"):
                main(isolated=True)
            self.assertIs(caught.exception, failure)
            self.read("failed" if cleanup_error else "blocked")
            self.assertEqual(self.cleanup, "failed" if cleanup_error else "passed")
            self.assertEqual(self.suites["SqlServerIntegrationTests"]["outcome"], "blocked")

    def test_aspire_prerequisite_blocks_later_stages(self):
        result = subprocess.run([sys.executable, ENG / "verify_aspire.py"], stderr=subprocess.PIPE)
        self.assertNotEqual(result.returncode, 0)
        self.read("blocked")
        self.assertEqual(self.suites["Seed"]["outcome"], "blocked")
        self.assertEqual(self.cleanup, "not_required")

    def test_cancelled_aspire_with_cleanup_failure(self):
        with patch("subprocess.Popen"), patch.object(verify_aspire, "verify", side_effect=SystemExit(143)), \
                patch.object(verify_aspire, "stop", side_effect=SystemExit("SECRET")), \
                self.assertRaises(SystemExit) as failure, report.run("aspire"):
            verify_aspire.run_host("private", {}, {})
        self.assertEqual(failure.exception.code, 143)
        self.assertEqual(self.read("failed")["reason"], "Cancelled")
        self.assertEqual(self.cleanup, "failed")

    def test_release_and_audit_entry_points(self):
        with patch("subprocess.check_output", side_effect=[b"", "v1.SECRET"]), \
                self.assertRaises(SystemExit):
            runpy.run_path(str(ENG / "verify-release.py"), run_name="__main__")
        self.read("blocked")
        self.assertEqual(self.cleanup, "passed")
        self.assertEqual(self.suites["clean"]["outcome"], "blocked")
        with patch.object(sys, "argv", ["audit_dependencies.py", "npm"]), \
                patch("subprocess.run", side_effect=OSError("SECRET")), self.assertRaises(SystemExit):
            runpy.run_path(str(ENG / "audit_dependencies.py"), run_name="__main__")
        self.read("failed")
        self.assertEqual(self.suites["npm"]["outcome"], "failed")

    def test_workspace_cleanup_preserves_primary_error(self):
        with patch("tempfile.TemporaryDirectory") as workspace:
            workspace.return_value.cleanup.side_effect = PermissionError("locked")
            with self.assertRaises(PermissionError), temporary_workspace("test"):
                pass
            with self.assertRaises(SystemExit) as failure, temporary_workspace("test"):
                raise SystemExit(130)
            self.assertEqual(failure.exception.code, 130)

    def test_publication_is_atomic_and_write_failure_preserves_primary_error(self):
        self.path.write_text("previous")
        with report.run("sample"):
            self.assertEqual(self.path.read_text(), "previous")
        self.read("passed")
        with patch.object(report, "write", side_effect=OSError("SECRET")):
            with self.assertRaises(SystemExit), report.run("sample"):
                pass
            with self.assertRaisesRegex(ValueError, "primary"), report.run("sample"):
                raise ValueError("primary")


if __name__ == "__main__":
    unittest.main()
