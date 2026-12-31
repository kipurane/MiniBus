"""Offline checks for the shared verification command."""

import contextlib
import io
import json
import os
import shutil
import tempfile
import time
from pathlib import Path
import subprocess
import signal
import unittest
import zipfile
from unittest.mock import patch

import verify
import verify_harness_consumer as harness


class HarnessConsumerTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def test_selects_one_packaged_redelivery_example(self):
        package = self.root / "example.nupkg"
        heading = "# Harness\n## Redeliver a committed message\n"
        example = "```csharp\nexample\n```\n"
        for count in (0, 1, 2):
            with self.subTest(count=count):
                with zipfile.ZipFile(package, "w") as archive:
                    archive.writestr("README.md", heading + example * count + "## Other\n" + example)
                if count == 1:
                    self.assertEqual(harness.read_example(package), "example\n")
                else:
                    with self.assertRaisesRegex(RuntimeError, "one redelivery example"):
                        harness.read_example(package)

    def test_requires_exactly_one_passing_example(self):
        trx = self.root / "result.trx"
        row = f'<UnitTestResult testName="{harness.EXAMPLE}" outcome="Passed"/>'
        for result in ("", row * 2, row.replace("Passed", "NotExecuted"), row.replace("Passed", "Failed"),
                       row.replace(harness.EXAMPLE, "OtherTest")):
            with self.subTest(result=result):
                trx.write_text(f"<Results>{result}</Results>")
                with self.assertRaisesRegex(RuntimeError, "pass once"):
                    harness.check_result(trx)

    def test_cached_archives_cannot_mask_missing_or_different_dependencies(self):
        packages = self.root / "feed"
        cache = self.root / "cache"
        packages.mkdir()
        (self.root / "obj").mkdir()
        assets = self.root / "obj/project.assets.json"
        libraries = {}
        for name in (harness.HARNESS, "MiniBus.AzureFunctions", "MiniBus.AzureServiceBus", "MiniBus.Core"):
            filename = f"{name}.1.0.0.nupkg"
            libraries[f"{name}/1.0.0"] = dict(type="package", path=name)
            (cache / name).mkdir(parents=True)
            (cache / name / filename.lower()).write_bytes(b"local")
            (packages / filename).write_bytes(b"local")
        assets.write_text(json.dumps(dict(libraries=libraries)))
        harness.check_restore(self.root, packages, "1.0.0", cache)
        (packages / "MiniBus.Core.1.0.0.nupkg").write_bytes(b"different")
        with self.assertRaisesRegex(RuntimeError, "restore the local MiniBus.Core"):
            harness.check_restore(self.root, packages, "1.0.0", cache)
        del libraries["MiniBus.Core/1.0.0"]
        assets.write_text(json.dumps(dict(libraries=libraries)))
        with self.assertRaisesRegex(RuntimeError, "reference MiniBus.Core"):
            harness.check_restore(self.root, packages, "1.0.0", cache)


class VerificationTests(unittest.TestCase):
    def setUp(self):
        stack = contextlib.ExitStack()
        self.addCleanup(stack.close)
        stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
        stack.enter_context(contextlib.redirect_stderr(io.StringIO()))
        stack.enter_context(patch.dict(os.environ, MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS="true",
                                      MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING="secret",
                                      MINIBUS_VERIFICATION_REPORT=""))
        self.stage = stack.enter_context(patch.object(verify, "run_stage"))
        self.run = stack.enter_context(patch.object(subprocess, "run"))
        self.run.return_value.stdout = "offline filter\n"

    def commands(self):
        return [call.args[0] for call in self.run.call_args_list]

    def test_full_is_serial_isolated_and_live_disabled(self):
        order = []
        self.stage.side_effect = lambda cmd, env: order.append(cmd)
        self.run.side_effect = lambda cmd, **kw: order.append(cmd) or self.run.return_value
        verify.main(["full"])
        python = verify.PYTHON
        self.assertEqual(order, [
            (verify.PYTHON, "eng/run-integration.py", "--preflight"),
            ("dotnet", "restore", "MiniBus.sln"),
            ("dotnet", "build", "MiniBus.sln", "--no-restore"),
            *[(python, f"eng/test_{suite}.py") for suite in
              ("integration_runner", "verify_aspire", "verification_report", "verify")],
            (python, "infra/test_stack.py"),
            (python, "eng/run-integration.py", "--offline-filter"),
            ("dotnet", "test", "MiniBus.sln", "--no-build", "-m:1", "--filter", "offline filter",
             "--", "RunConfiguration.TreatNoTestsAsError=true"),
            (verify.NPM, "ci"), (verify.NPM, "test"), (verify.NPM, "run", "build"),
            (verify.PYTHON, "eng/run-integration.py", "--isolated"),
            (python, "eng/verify_aspire.py"),
            (python, "eng/verify-release.py"),
            (python, "eng/audit_dependencies.py", "nuget"),
            (python, "eng/audit_dependencies.py", "npm"),
        ])
        stages = [call.args[1] for call in self.stage.call_args_list]
        for env in stages + [call.kwargs["env"] for call in self.run.call_args_list]:
            self.assertEqual(env["MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS"], "false")
            self.assertNotIn("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING", env)

    def test_dotnet_only_runs_serial_offline_solution(self):
        verify.main(["quick", "dotnet"])
        self.assertEqual(self.commands(), [
            ("dotnet", "restore", "MiniBus.sln"),
            ("dotnet", "build", "MiniBus.sln", "--no-restore"),
            (verify.PYTHON, "eng/run-integration.py", "--offline-filter"),
            ("dotnet", "test", "MiniBus.sln", "--no-build", "-m:1", "--filter", "offline filter",
             "--", "RunConfiguration.TreatNoTestsAsError=true"),
        ])
        for call in self.run.call_args_list:
            self.assertTrue(call.kwargs["check"])
            self.assertEqual(call.kwargs["env"]["MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS"], "false")
            self.assertNotIn("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING", call.kwargs["env"])
        self.stage.assert_not_called()

    def test_dotnet_stops_at_failed_command_or_empty_selection(self):
        for index in range(4):
            with self.subTest(index=index):
                self.run.reset_mock()
                self.run.side_effect = [self.run.return_value] * index + [subprocess.CalledProcessError(17, "step")]
                with self.assertRaises(subprocess.CalledProcessError) as failure:
                    verify.main(["quick", "dotnet"])
                self.assertEqual(failure.exception.returncode, 17)
                self.assertEqual(self.run.call_count, index + 1)
        self.run.side_effect = None
        self.run.return_value.stdout = " "
        with self.assertRaisesRegex(SystemExit, "offline test filter"):
            verify.main(["quick", "dotnet"])
        self.assertEqual(self.commands()[-1][-1], "--offline-filter")

    def test_ci_selections(self):
        verify.main(["quick", "client"])
        self.assertEqual(self.commands(), [(verify.NPM, "ci"), (verify.NPM, "test"), (verify.NPM, "run", "build")])
        self.assertEqual(self.run.call_args.kwargs["cwd"], verify.CLIENT)
        self.run.reset_mock()
        verify.main(["quick", "solution", "--check-emulator-skips"])
        self.assertIn((verify.PYTHON, "infra/test_stack.py"), self.commands())
        self.assertIn((verify.PYTHON, "eng/test_emulator_skips.py"), self.commands())
        self.assertFalse(any(cmd[0] == verify.NPM for cmd in self.commands()))
        verify.main(["audit", "nuget", "--expected-rid", "linux-x64"])
        verify.main(["audit", "npm"])
        verify.main(["integration"])
        verify.main(["integration", "--isolated", "--solution"])
        self.assertEqual([c.args[0] for c in self.stage.call_args_list], [
            (verify.PYTHON, "eng/audit_dependencies.py", "nuget", "--expected-rid", "linux-x64"),
            (verify.PYTHON, "eng/audit_dependencies.py", "npm"),
            (verify.PYTHON, "eng/run-integration.py",),
            (verify.PYTHON, "eng/run-integration.py", "--isolated", "--solution"),
        ])
        self.assertNotIn(verify.REPORT, self.stage.call_args.args[1])

    def test_sql_forwards_only_focused_selection(self):
        verify.main(["sql"])
        verify.main(["sql", "--filter", "Cleanup_"])
        self.assertEqual([c.args[0] for c in self.stage.call_args_list], [
            (verify.PYTHON, "eng/run-integration.py", "--sql"),
            (verify.PYTHON, "eng/run-integration.py", "--sql", "--filter", "Cleanup_"),
        ])
        for flags in (["sql", "--solution"], ["integration", "--filter", "Cleanup_"]):
            with self.assertRaises(SystemExit):
                verify.main(flags)
        self.assertEqual(self.stage.call_count, 2)

    def test_desktop_requires_isolation_and_forwards_flag(self):
        with self.assertRaises(SystemExit):
            verify.main(["integration", "--verify-desktop"])
        self.stage.assert_not_called()
        verify.main(["integration", "--isolated", "--verify-desktop"])
        self.assertEqual(self.stage.call_args.args[0],
                         (verify.PYTHON, "eng/run-integration.py", "--isolated", "--verify-desktop"))

    def test_browser_blocks_before_pack_when_emulator_management_is_missing(self):
        with patch("verify_browser.socket.create_connection", side_effect=[contextlib.nullcontext(), OSError()]):
            with self.assertRaisesRegex(SystemExit, "5300"):
                verify.main(["browser"])
        self.stage.assert_not_called()

    def test_browser_failure_propagates_and_removes_only_the_disposable_host(self):
        def fail_browser(command, env):
            self.assertNotIn("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING", env)
            if command[1].endswith("BrowserSmoke.dll"):
                self.assertTrue(Path(command[2]).is_dir())
                raise SystemExit(17)

        self.stage.side_effect = fail_browser
        with patch("verify_browser.socket.create_connection"), \
                patch("verify_browser.prepare_host", side_effect=lambda web, packages, host: host.mkdir()):
            with self.assertRaises(SystemExit) as failure:
                verify.main(["browser"])
        self.assertEqual(failure.exception.code, 17)
        commands = [call.args[0] for call in self.stage.call_args_list]
        self.assertEqual([cmd[1] for cmd in commands[:2]], ["pack", "build"])
        self.assertFalse(Path(commands[-1][2]).parent.exists())

    def test_rejects_conflicting_options_before_execution(self):
        for args in (["quick", "dotnet", "--check-emulator-skips"],
                     ["quick", "client", "--check-emulator-skips"], ["audit", "npm", "--expected-rid", "x"],
                     ["full", "--live"]):
            with self.assertRaises(SystemExit) as failure:
                verify.main(args)
            self.assertEqual(failure.exception.code, 2)
        self.run.assert_not_called()
        self.stage.assert_not_called()

    def test_empty_filter_never_runs_unfiltered_solution(self):
        self.run.return_value.stdout = " "
        with self.assertRaisesRegex(SystemExit, "offline test filter"):
            verify.main(["full"])
        self.assertEqual(self.commands()[-1][-1], "--offline-filter")
        self.stage.assert_called_once()

    def test_runner_failure_stops_full_and_preserves_exit_code(self):
        self.stage.side_effect = [None, SystemExit(42)]
        with self.assertRaises(SystemExit) as failure:
            verify.main(["full"])
        self.assertEqual(failure.exception.code, 42)
        self.assertEqual(self.stage.call_count, 2)


@unittest.skipIf(os.name == "nt", "Unix executable and SIGTERM fixtures")
class ReportingTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.path = self.root / "result.json"
        eng = self.root / "eng"
        eng.mkdir()
        for name in ("verify.py", "verification_report.py", "verification_process.py"):
            shutil.copy(verify.ROOT / "eng" / name, eng)
        self.env = dict(os.environ, MINIBUS_VERIFICATION_REPORT=str(self.path),
                        PATH=str(self.root) + os.pathsep + os.environ["PATH"])
        self.command = [verify.PYTHON, str(eng / "verify.py"), "full"]
        self.script("eng/run-integration.py", """
import os, signal, sys, time
from pathlib import Path
from verification_report import report
if "--offline-filter" in sys.argv:
    print("offline")
    sys.exit()
preflight = "--preflight" in sys.argv
with report.run("preflight" if preflight else "integration"):
    if preflight and os.getenv("FAIL"):
        print("SECRET")
        raise SystemExit(42)
    if not preflight:
        def cancel(*args):
            raise SystemExit(143)
        signal.signal(signal.SIGTERM, cancel)
        try:
            if os.getenv("WAIT"):
                Path("ready").touch()
                time.sleep(20)
        finally:
            with report.teardown():
                Path("cleaned").touch()
    report.record("Probe", "blocked" if preflight else "passed")
""")
        for name in ("verify_aspire", "verify-release", "audit_dependencies"):
            self.script(f"eng/{name}.py", """
from verification_report import report
with report.run("fixture"):
    report.record("Check", "passed")
""")
        for name in ("integration_runner", "verify_aspire", "verification_report", "verify"):
            self.script(f"eng/test_{name}.py", "pass")
        (self.root / "infra").mkdir()
        self.script("infra/test_stack.py", "pass")
        self.script("dotnet", """
import sys
from pathlib import Path
if "test" in sys.argv:
    directory = Path(sys.argv[sys.argv.index("--results-directory") + 1])
    (directory / "a.trx").write_text('<Results><UnitTestResult testName="SECRET" outcome="Passed"/>'
                                     '<UnitTestResult outcome="NotExecuted"/></Results>')
""")
        self.script(verify.NPM, "pass")
        (self.root / "src/MiniBus.Tooling.Web/ClientApp").mkdir(parents=True)

    def script(self, name, body):
        path = self.root / name
        path.write_text("#!" + verify.PYTHON + "\n" + body)
        path.chmod(0o755)

    def read(self):
        raw = self.path.read_text()
        self.assertNotIn("SECRET", raw)
        data = json.loads(raw)
        saved = self.root / data["runId"] / "summary.json"
        self.assertEqual(data, json.loads(saved.read_text()))
        self.stages = {stage["name"]: stage for stage in data["stages"]}
        return data

    def test_second_run_fails_before_quick_without_reusing_first_results(self):
        subprocess.run(self.command, env=self.env, check=True, capture_output=True)
        first = self.read()
        self.assertEqual(first["outcome"], "passed")
        self.assertEqual(self.stages["preflight"]["report"]["outcome"], "blocked")
        rows = self.stages["quick"]["report"]["suites"]
        tests = next(r for r in rows if r["unit"] == "test")
        self.assertEqual(tests["counts"], dict(passed=1, skipped=1, failed=0))
        self.assertTrue(any(r["outcome"] == "excluded" for r in rows))
        self.assertEqual(self.stages["integration"]["report"]["cleanup"]["outcome"], "passed")
        self.assertEqual(list(self.stages)[-2:], ["nuget", "npm"])
        result = subprocess.run(self.command, env=dict(self.env, FAIL="1"), capture_output=True)
        self.assertEqual(result.returncode, 42)
        second = self.read()
        self.assertNotEqual(first["runId"], second["runId"])
        self.assertEqual(second["outcome"], "failed")
        for stage in second["stages"][1:]:
            self.assertEqual(stage["outcome"], "not_started")
            self.assertNotIn("report", stage)
        self.assertEqual(json.loads((self.root / first["runId"] / "summary.json").read_text()), first)

    def test_quick_preserves_partial_counts_and_suppresses_failure_text(self):
        self.script("dotnet", """
import sys
from pathlib import Path
if "test" in sys.argv:
    directory = Path(sys.argv[sys.argv.index("--results-directory") + 1])
    (directory / "partial.trx").write_text('<Results><UnitTestResult outcome="Failed"/></Results>')
    (directory / "broken.trx").write_text('SECRET')
    sys.exit(17)
""")
        result = subprocess.run(self.command, env=self.env, capture_output=True)
        self.assertEqual(result.returncode, 17)
        self.assertEqual(self.read()["outcome"], "failed")
        rows = self.stages["quick"]["report"]["suites"]
        self.assertEqual(next(r for r in rows if r["unit"] == "test")["counts"]["failed"], 1)
        self.assertEqual(self.stages["integration"]["outcome"], "not_started")

    def test_single_stage_keeps_version_one_and_missing_report_fails_closed(self):
        command = [*self.command[:-1], "preflight"]
        subprocess.run(command, env=self.env, check=True, capture_output=True)
        first = json.loads(self.path.read_text())
        self.assertEqual(first["schemaVersion"], 1)
        self.assertEqual(first["outcome"], "blocked")
        self.script("eng/run-integration.py", "pass")
        result = subprocess.run(command, env=self.env, capture_output=True)
        self.assertEqual(result.returncode, 1)
        second = self.read()
        self.assertEqual(second["outcome"], "failed")
        self.assertNotEqual(first["runId"], second["runId"])
        self.assertNotIn("report", self.stages["preflight"])

    def test_logged_termination_waits_for_real_cleanup(self):
        self.check_termination([verify.PYTHON, str(verify.ROOT / "eng/run_logged.py"),
                                str(self.root / "output.log"), *self.command])

    def test_termination_waits_for_real_cleanup_and_prevents_later_stages(self):
        self.check_termination(self.command)

    def check_termination(self, command):
        with subprocess.Popen(command, env=dict(self.env, WAIT="1"), stdout=subprocess.DEVNULL) as child:
            deadline = time.monotonic() + 10
            while not (self.root / "ready").exists() and child.poll() is None and time.monotonic() < deadline:
                time.sleep(.02)
            child.terminate()
            self.assertEqual(child.wait(timeout=5), 143)
        self.assertTrue((self.root / "cleaned").exists())
        self.assertEqual(self.read()["reason"], "Cancelled")
        self.assertEqual(self.stages["integration"]["report"]["cleanup"]["outcome"], "passed")
        self.assertEqual(self.stages["aspire"]["outcome"], "not_started")


class LoggedCommandTests(unittest.TestCase):
    def test_tail_keeps_status_and_combined_log_without_overwriting(self):
        with tempfile.TemporaryDirectory(prefix="logged check ") as directory:
            for status in (0, 42):
                log = Path(directory) / f"result {status}.log"
                command = [verify.PYTHON, str(verify.ROOT / "eng/run_logged.py"), str(log),
                           verify.PYTHON, "-c", "import sys; print('first', flush=True); "
                           "print(*range(20), flush=True, sep=chr(10)); print('last', file=sys.stderr); "
                           f"sys.exit({status})"]
                result = subprocess.run(command, capture_output=True, text=True, timeout=15)
                self.assertEqual(result.returncode, status, result.stderr)
                lines = log.read_text().splitlines()
                self.assertEqual(lines, ["first", *map(str, range(20)), "last"])
                self.assertEqual(result.stdout.splitlines(), lines[-20:])
                self.assertNotEqual(subprocess.run(command, capture_output=True, timeout=15).returncode, 0)
                self.assertEqual(log.read_text().splitlines(), lines)


class RunnerTests(unittest.TestCase):
    def test_full_failure_from_checkout_with_spaces_keeps_report_and_exit_code(self):
        with tempfile.TemporaryDirectory(prefix="verification path ") as directory:
            root = Path(directory)
            eng = root / "eng"
            eng.mkdir()
            for name in ("verify.py", "verification_report.py", "verification_process.py"):
                shutil.copy(verify.ROOT / "eng" / name, eng)
            (eng / "run-integration.py").write_text("""
import sys
from verification_report import report
assert sys.argv[1:] == ["--preflight"]
with report.run("preflight"):
    sys.exit(42)
""")
            report = root / "report folder" / "result file.json"
            env = dict(os.environ, MINIBUS_VERIFICATION_REPORT=str(report))
            result = subprocess.run([verify.PYTHON, eng / "verify.py", "full"], env=env, capture_output=True)
            self.assertEqual(result.returncode, 42, result.stderr)
            stages = json.loads(report.read_text())["stages"]
            self.assertEqual(stages[0]["report"]["outcome"], "failed")
            self.assertTrue(all(row["outcome"] == "not_started" for row in stages[1:]))

    def test_generated_app_paths_and_local_sources(self):
        import verify_templates
        with tempfile.TemporaryDirectory(prefix="template path ") as directory, patch("subprocess.run") as run:
            root = Path(directory)
            shutil.copy(verify.ROOT / "Directory.Build.props", root)
            generated = root / "generated"
            generated.mkdir()
            ignore = generated / ".gitignore"
            ignore.write_bytes(b"local.settings.json\r\n")
            verify_templates.verify(root, root, False)
            install, generate, checklist, build = [c.args[0] for c in run.call_args_list]
            self.assertEqual(install[3].parent, root / "artifacts/packages")
            self.assertEqual(generate[-1], generated)
            self.assertEqual(checklist, (verify.PYTHON, root / "eng/verify-template-checklist.py", generated))
            self.assertEqual(build[2], generated / "TemplateVerificationApp.csproj")
            self.assertEqual(build[6], install[3].parent)

    def test_child_exit_code_reaches_caller(self):
        with self.assertRaises(SystemExit) as failure:
            verify.run_stage([verify.PYTHON, "-c", "exit(42)"], {})
        self.assertEqual(failure.exception.code, 42)

    def test_termination_waits_for_cleanup_and_stops_even_if_child_returns_zero(self):
        with patch.object(subprocess, "Popen") as popen:
            child = popen.return_value.__enter__.return_value
            def finish():
                signal.getsignal(signal.SIGTERM)(signal.SIGTERM, None)
                child.terminate.assert_called_once()
                return 0

            child.wait.side_effect = finish
            with self.assertRaises(SystemExit) as failure:
                verify.run_stage(["runner"], {})
            self.assertEqual(failure.exception.code, 143)


if __name__ == "__main__":
    unittest.main()
