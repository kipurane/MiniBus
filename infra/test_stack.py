import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from cleanup import cleanup


def find_bicep():
    compiler = shutil.which("bicep")
    if compiler:
        return compiler
    config = os.environ.get("AZURE_CONFIG_DIR") or Path.home() / ".azure"
    name = "bicep.exe" if os.name == "nt" else "bicep"
    compiler = shutil.which(str(Path(config) / "bin" / name))
    if compiler:
        return compiler
    if os.environ.get("MINIBUS_REQUIRE_BICEP") == "1":
        raise AssertionError("Bicep required. Install it on PATH or with az bicep install.")
    raise unittest.SkipTest("Bicep unavailable on PATH and in the Azure CLI directory")


class BicepDiscoveryTests(unittest.TestCase):
    def test_prefers_path_then_azure_installation(self):
        with tempfile.TemporaryDirectory() as directory, patch.dict(os.environ, AZURE_CONFIG_DIR=directory):
            executable = Path(directory) / "bin" / ("bicep.exe" if os.name == "nt" else "bicep")
            executable.parent.mkdir()
            executable.touch(mode=0o755)
            with patch("shutil.which", return_value="system") as lookup:
                self.assertEqual(find_bicep(), "system")
                lookup.assert_called_once_with("bicep")
            with patch.dict(os.environ, PATH=directory):
                self.assertEqual(find_bicep(), str(executable))

    def test_missing_compiler_skips_locally_and_fails_required_run(self):
        with patch("shutil.which", return_value=None), patch.dict(os.environ, MINIBUS_REQUIRE_BICEP=""):
            with self.assertRaises(unittest.SkipTest):
                find_bicep()
            os.environ["MINIBUS_REQUIRE_BICEP"] = "1"
            with self.assertRaisesRegex(AssertionError, "Bicep required"):
                find_bicep()


@patch("builtins.input", return_value="owned")
class CleanupTests(unittest.TestCase):
    root = "/subscriptions/sub/resourceGroups/owned/providers/"
    snapshot = {
        "id": root + "Microsoft.Resources/deploymentStacks/minibus",
        "resources": [{"id": root + "Microsoft.Web/sites/app"}],
    }

    @patch("cleanup.subprocess.run")
    @patch("cleanup.subprocess.check_output")
    def test_only_deletes_reviewed_stack(self, show, run, confirm):
        show.return_value = json.dumps(self.snapshot)
        cleanup("sub", "owned", self.snapshot)
        confirm.assert_called_once()
        show.assert_called_once_with([
            "az", "stack", "group", "show", "--subscription", "sub",
            "--resource-group", "owned", "--name", "minibus", "-o", "json"])
        run.assert_called_once_with([
            "az", "stack", "group", "delete", "--subscription", "sub",
            "--resource-group", "owned", "--name", "minibus",
            "--action-on-unmanage", "deleteResources"], check=True)

    @patch("cleanup.subprocess.run")
    @patch("cleanup.subprocess.check_output")
    def test_refuses_changed_shared_empty_or_wrong_target(self, show, run, confirm):
        shared = {"id": self.root + "Microsoft.Storage/storageAccounts/shared"}
        external = {"id": shared["id"].replace("/owned/", "/shared/")}
        outside = dict(self.snapshot, resources=[external])
        show.return_value = json.dumps(outside)
        with self.assertRaises(ValueError):
            cleanup("sub", "owned", outside)
        show.assert_not_called()
        for resources in [[], [external], [shared], self.snapshot["resources"] + [shared]]:
            show.return_value = json.dumps(dict(self.snapshot, resources=resources))
            with self.assertRaises(ValueError):
                cleanup("sub", "owned", self.snapshot)
        with self.assertRaises(ValueError):
            cleanup("sub", "other", self.snapshot)
        run.assert_not_called()

    @patch("cleanup.subprocess.run")
    @patch("cleanup.subprocess.check_output")
    def test_refuses_unconfirmed_children_even_with_matching_inventory(self, show, run, confirm):
        show.return_value = json.dumps(self.snapshot)
        confirm.return_value = ""
        with self.assertRaisesRegex(ValueError, "ownership"):
            cleanup("sub", "owned", self.snapshot)
        run.assert_not_called()


class TemplateTests(unittest.TestCase):
    def test_benchmark_driver_can_read_sagas_for_counter_verification(self):
        instructions = Path(__file__).with_name("README.md").read_text()
        grants = [line for line in instructions.splitlines()
                  if " ON MiniBus.Sagas TO [<driver>]" in line]
        self.assertEqual(grants, ["GRANT SELECT ON MiniBus.Sagas TO [<driver>];"])

    def test_worker_can_validate_schema_before_processing(self):
        instructions = Path(__file__).with_name("README.md").read_text()
        for table, rights in [("Inbox", "SELECT, INSERT"), ("Outbox", "SELECT, INSERT"),
                              ("Sagas", "SELECT, INSERT, UPDATE")]:
            self.assertIn(f"GRANT {rights} ON MiniBus.{table} TO [<prefix>-worker];", instructions)

    def test_profiles(self):
        compiler = find_bicep()
        main = Path(__file__).with_name("main.bicep").resolve()
        template = json.loads(subprocess.check_output([compiler, "build", main, "--stdout"]))
        compiled = json.dumps(template)
        for value in ("billing-queue", "billing-receipts", "billing-timeouts", "inventory-queue",
                      "domain-events", "$Default", "sys.Label = 'billing.invoice-created'",
                      "ServiceBus__fullyQualifiedNamespace", "BillingOutboxDispatchSchedule",
                      "BenchmarkSql", "BenchmarkBus", "minibus-benchmark", "MiniBusBenchmark",
                      "minibus-payloads", "APPLICATIONINSIGHTS_CONNECTION_STRING",
                      "090c5cfd-751d-490a-894a-3ce6f1109419", "69a216fc-b8fb-44d8-bc22-1f3c2cd27a39"):
            self.assertIn(value, compiled, value)
        modules = template["resources"]
        self.assertEqual(template["variables"]["benchmark"], "[equals(parameters('workload').kind, 'benchmark')]")
        self.assertEqual(template["variables"]["roles"],
                         "[if(variables('benchmark'), createArray('receiver'), createArray('worker', 'dispatcher'))]")
        for name in ("permissions", "payloads"):
            self.assertEqual(modules[name]["condition"], "[not(variables('benchmark'))]")
        for name in ("broker", "hosts"):
            self.assertEqual(modules[name]["properties"]["parameters"]["benchmark"]["value"],
                             "[variables('benchmark')]")
        broker = modules["broker"]["properties"]["template"]
        self.assertTrue(broker["variables"]["names"].startswith(
            "[if(parameters('benchmark'), createArray('minibus-benchmark'),"))
        for resource in broker["resources"]:
            if "/topics" in resource["type"]:
                self.assertEqual(resource["condition"], "[not(parameters('benchmark'))]")
            if resource["type"].endswith("/authorizationRules"):
                self.assertEqual(resource["condition"], "[parameters('benchmark')]")
                rights = ["Send"] if "/queues/" in resource["type"] else ["Manage", "Listen", "Send"]
                self.assertCountEqual(resource["properties"]["rights"], rights)
        self.assertNotIn("defaultValue", template["parameters"]["startedUtc"])
        for key in ("dispatcher", "payloadAccount"):
            expression = modules["permissions"]["properties"]["parameters"][key]
            self.assertTrue(expression.startswith("[if(variables('benchmark'), createObject('value', ''), "), expression)
        self.assertEqual(broker["variables"]["inputQueue"], "billing-queue")
        self.assertEqual(broker["variables"]["timeoutQueue"], "billing-timeouts")
        self.assertEqual(broker["outputs"]["workerQueues"]["value"],
                         ["[variables('inputQueue')]", "[variables('timeoutQueue')]"])
        self.assertEqual(modules["permissions"]["properties"]["parameters"]["workerQueues"]["value"],
                         "[reference('broker').outputs.workerQueues.value]")
        grants = modules["permissions"]["properties"]["template"]["resources"]
        listen = next(grant for grant in grants if grant.get("copy", {}).get("name") == "listen")
        self.assertEqual(listen["copy"]["count"], "[length(parameters('workerQueues'))]")
        self.assertIn("parameters('workerQueues')[copyIndex()]", listen["scope"])
        self.assertCountEqual(
            [(grant["properties"]["principalId"], grant["scope"].split("'")[1],
              grant["properties"]["roleDefinitionId"]) for grant in grants],
            [("[parameters('worker')]", "Microsoft.ServiceBus/namespaces/queues", "[variables('triggerOwner')]"),
             ("[parameters('worker')]", "Microsoft.ServiceBus/namespaces/topics/subscriptions", "[variables('triggerOwner')]"),
             ("[parameters('dispatcher')]", "Microsoft.ServiceBus/namespaces/topics", "[variables('send')]"),
             ("[parameters('dispatcher')]", "Microsoft.ServiceBus/namespaces/queues", "[variables('send')]"),
             ("[parameters('worker')]", "Microsoft.Storage/storageAccounts/blobServices/containers",
              "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'ba92f5b4-2d11-453d-a403-e96b0029c9fe')]")])
        self.assertNotIn("listKeys", json.dumps(template["outputs"]))
        with tempfile.TemporaryDirectory(dir=main.parent) as directory:
            params = Path(directory) / "test.bicepparam"
            for profile, valid in [
                ("kind: 'billing'", True),
                ("kind: 'benchmark', hours: 2, budgetUsd: 10", True),
                ("kind: 'benchmark'", False),
                ("kind: 'benchmark', hours: 25, budgetUsd: 10", False),
                ("kind: 'benchmark', hours: 2, budgetUsd: 0", False),
            ]:
                params.write_text(f"using '../main.bicep'\nparam workload = {{ {profile} }}\n"
                                  "param startedUtc = '2026-01-01T00:00:00Z'\nparam adminGroup = 'group'\nparam adminId = 'id'\n")
                result = subprocess.run([compiler, "build-params", params, "--stdout"],
                                        capture_output=True, text=True)
                self.assertEqual(valid, result.returncode == 0, profile + result.stderr)


if __name__ == "__main__":
    unittest.main()
