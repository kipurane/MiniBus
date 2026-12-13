"""Offline regression checks for the dependency audit commands."""
from contextlib import redirect_stdout
import io
import json
import subprocess
import sys
import unittest
from unittest.mock import Mock, patch

sys.dont_write_bytecode = True
import audit_dependencies as audit


class DependencyAuditTests(unittest.TestCase):
    @patch.object(audit, "ASSETS")
    @patch("subprocess.run")
    def test_native_dashboard_and_nuget_policy(self, run, assets):
        assets.read_text.return_value = json.dumps({
            "libraries": {"Aspire.Dashboard.Sdk.osx-arm64/13.6.5": {}}
        })
        audit.audit_nuget("osx-arm64")
        args = run.call_args.args[0]
        self.assertIn("-p:NuGetAudit=true", args)
        self.assertIn("-p:NuGetAuditMode=all", args)
        self.assertIn("-p:NuGetAuditLevel=low", args)
        self.assertIn("-warnaserror:NU1900,NU1903,NU1904,NU1905", args)
        self.assertTrue(run.call_args.kwargs["check"])
        with self.assertRaisesRegex(ValueError, "linux-x64"):
            audit.audit_nuget("linux-x64")
        run.side_effect = subprocess.CalledProcessError(1, args)
        with self.assertRaises(subprocess.CalledProcessError):
            audit.audit_nuget("osx-arm64")

    def test_severity_and_indirect_advisory(self):
        packages = {"node_modules/app": {"version": "2.0.0"},
                    "node_modules/app/node_modules/lib": {"version": "1.2.3"}}
        for severity in ("low", "moderate", "high", "critical"):
            with self.subTest(severity=severity):
                report = {
                    "auditReportVersion": 2,
                    "metadata": {"vulnerabilities": {
                        "total": 2, "high": 0, "critical": 0, severity: 2}},
                    "vulnerabilities": {
                        "app": {"severity": severity, "nodes": ["node_modules/app"],
                                "via": ["lib"]},
                        "lib": {"severity": severity, "nodes": ["node_modules/app/node_modules/lib"],
                                "via": ["app", {"url": "https://example.org/advisory"}]},
                    },
                }
                with redirect_stdout(io.StringIO()) as output:
                    failed = audit.report_npm(report, packages)
                self.assertEqual(failed, severity in ("high", "critical"))
                self.assertIn(f"{severity} app 2.0.0 https://example.org/advisory", output.getvalue())
                self.assertIn(f"{severity} lib 1.2.3 https://example.org/advisory", output.getvalue())

    @patch("subprocess.run")
    def test_npm_registry_failure_is_not_clean(self, run):
        run.return_value = Mock(stdout='{"error": {}}', returncode=1)
        with self.assertRaisesRegex(ValueError, "retrieve advisories"):
            audit.audit_npm()
        run.return_value = Mock(stdout="", returncode=1)
        with self.assertRaises(ValueError):
            audit.audit_npm()


if __name__ == "__main__":
    unittest.main()
