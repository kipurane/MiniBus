"""Offline regression checks for the local integration command."""

import os
import runpy
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

runner = runpy.run_path(str(Path(__file__).with_name("run-integration.py")))


class IntegrationRunnerTests(unittest.TestCase):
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
