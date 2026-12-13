"""Offline checks for the shared verification command."""

import contextlib
import io
import os
from pathlib import Path
import subprocess
import signal
import unittest
from unittest.mock import patch

import verify


class VerificationTests(unittest.TestCase):
    def setUp(self):
        stack = contextlib.ExitStack()
        self.addCleanup(stack.close)
        stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
        stack.enter_context(contextlib.redirect_stderr(io.StringIO()))
        stack.enter_context(patch.dict(os.environ, MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS="true",
                                      MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING="secret",
                                      MINIBUS_VERIFICATION_REPORT="result.json"))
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
            ("./eng/test-integration.sh", "--preflight"),
            ("dotnet", "restore", "MiniBus.sln"),
            ("dotnet", "build", "MiniBus.sln", "--no-restore"),
            *[(python, f"eng/test_{suite}.py") for suite in
              ("integration_runner", "verify_aspire", "verification_report", "verify")],
            (python, "eng/run-integration.py", "--offline-filter"),
            ("dotnet", "test", "MiniBus.sln", "--no-build", "-m:1", "--filter", "offline filter",
             "--", "RunConfiguration.TreatNoTestsAsError=true"),
            ("npm", "ci"), ("npm", "run", "build"),
            ("./eng/test-integration.sh", "--isolated"),
            (python, "eng/verify_aspire.py"),
            (python, "eng/verify-release.py"),
            (python, "eng/audit_dependencies.py", "nuget"),
            (python, "eng/audit_dependencies.py", "npm"),
        ])
        stages = [call.args[1] for call in self.stage.call_args_list]
        self.assertEqual([Path(env[verify.REPORT]).name for env in stages],
                         [f"result-{name}.json" for name in ("preflight", "integration", "aspire",
                                                             "release", "nuget", "npm")])
        for env in stages + [call.kwargs["env"] for call in self.run.call_args_list]:
            self.assertEqual(env["MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS"], "false")
            self.assertNotIn("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING", env)

    def test_ci_selections(self):
        verify.main(["quick", "client"])
        self.assertEqual(self.commands(), [("npm", "ci"), ("npm", "run", "build")])
        self.assertEqual(self.run.call_args.kwargs["cwd"], verify.CLIENT)
        self.run.reset_mock()
        verify.main(["quick", "solution", "--check-emulator-skips"])
        self.assertIn((verify.PYTHON, "eng/test_emulator_skips.py"), self.commands())
        self.assertFalse(any(cmd[0] == "npm" for cmd in self.commands()))
        verify.main(["audit", "nuget", "--expected-rid", "linux-x64"])
        verify.main(["audit", "npm"])
        verify.main(["integration"])
        verify.main(["integration", "--isolated", "--solution"])
        self.assertEqual([c.args[0] for c in self.stage.call_args_list], [
            (verify.PYTHON, "eng/audit_dependencies.py", "nuget", "--expected-rid", "linux-x64"),
            (verify.PYTHON, "eng/audit_dependencies.py", "npm"),
            ("./eng/test-integration.sh",),
            ("./eng/test-integration.sh", "--isolated", "--solution"),
        ])
        self.assertEqual(self.stage.call_args.args[1][verify.REPORT], str(Path("result.json").absolute()))

    def test_rejects_conflicting_options_before_execution(self):
        for args in (["quick", "client", "--check-emulator-skips"], ["audit", "npm", "--expected-rid", "x"],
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


class RunnerTests(unittest.TestCase):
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
