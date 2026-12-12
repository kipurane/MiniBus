"""Exercise the installed xUnit adapter on a worker without a local emulator."""

import os
import runpy
import socket
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

runner = runpy.run_path(str(Path(__file__).with_name("run-integration.py")))


class EmulatorSkipTests(unittest.TestCase):
    def test_offline_skips_are_visible_and_rejected_by_required_run(self):
        try:
            with socket.create_connection(("localhost", 5672), timeout=1):
                self.fail("This check requires localhost:5672 to be offline.")
        except OSError:
            pass

        project = Path("tests/MiniBus.AcceptanceTests")
        suite = "ServiceBusEmulatorBillingWorkflowTests"
        suites = {suite: runner["SUITES"][project.name][suite]}
        env = os.environ.copy()
        env.pop("MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING", None)
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "offline.trx"
            run = subprocess.run(
                ["dotnet", "test", str(project), "--no-build", "--filter", f"FullyQualifiedName~{suite}",
                 "--results-directory", directory, "--logger", f"trx;LogFileName={report.name}",
                 "--logger", "console;verbosity=normal"],
                env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=90)
            self.assertEqual(run.returncode, 0, run.stdout)
            self.assertIn("localhost:5672", run.stdout)
            self.assertNotIn("$XunitDynamicSkip$", run.stdout)
            results = ET.parse(report).findall(".//{*}UnitTestResult")
            for result in results:
                self.assertEqual(result.get("outcome"), "NotExecuted", result.get("testName"))
            runner["require_cases"](project, suites, {result.get("testName") for result in results})
            with self.assertRaisesRegex(SystemExit, "Required test did not pass"):
                runner["verify"](project, suites, report)


if __name__ == "__main__":
    unittest.main()
