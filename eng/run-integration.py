"""Start the Billing dependencies and require all local infrastructure tests to pass."""

import argparse
import os
import re
import socket
import subprocess
import tempfile
import time
import xml.etree.ElementTree as ET
from pathlib import Path

RUNTIME = "docker" if os.environ.get("MINIBUS_CONTAINER_RUNTIME") == "docker" else "podman"
COMPOSE = "samples/MiniBus.Samples.Billing.FunctionApp/servicebus-emulator/compose.yaml"
EMULATOR = "minibus-billing-servicebus-emulator"
CONTAINERS = [EMULATOR, EMULATOR + "-sql", "minibus-billing-functions-storage"]
SUITES = {
    "MiniBus.AcceptanceTests": {
        "ServiceBusEmulatorBillingWorkflowTests": "ServiceBusEmulatorBillingWorkflowTests.cs",
        "SqlBackedReferenceSolutionAcceptanceTests": "ReferenceSolutionAcceptanceTests.cs",
    },
    "MiniBus.Persistence.Sql.Tests": {"SqlServerIntegrationTests": "SqlServerIntegrationTests.cs"},
    "MiniBus.Tooling.Sql.Tests": {"SqlMiniBusToolingReaderIntegrationTests": "SqlMiniBusToolingReaderIntegrationTests.cs"},
    "MiniBus.Persistence.AzureStorage.Tests": {"AzureStoragePayloadStoreIntegrationTests": "AzureStoragePayloadStoreIntegrationTests.cs"},
}


def container_output(*args):
    result = subprocess.run([RUNTIME, *args], capture_output=True, text=True, timeout=15)
    return result.stdout.strip() if result.returncode == 0 else ""


def running():
    states = container_output("inspect", "--format", "{{.State.Running}}", *CONTAINERS)
    return states.split() == ["true"] * len(CONTAINERS)


def ready():
    if not running():
        return False
    # Docker exposes StartedAt as an RFC3339 string, Podman as a time object.
    timestamp = "{{.State.StartedAt}}" if RUNTIME == "docker" else "{{.State.StartedAt.Unix}}"
    started = container_output("inspect", "--format", timestamp, EMULATOR)
    if not started or started == "<no value>":
        return False
    logs = container_output("logs", "--since", started, EMULATOR)
    if "User defined entities created for SB Emulator" not in logs or "Emulator Service is Successfully Up!" not in logs:
        return False
    try:
        for port in (5672, 14333, 10000):
            with socket.create_connection(("localhost", port), timeout=1):
                pass
    except OSError:
        return False
    return True


def ensure_stack():
    timeout = os.environ.get("MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS", "180")
    if not timeout.isdecimal() or int(timeout) <= 0:
        raise SystemExit("Set MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS to a positive integer.")
    if not running():
        if os.environ.get("ACCEPT_EULA") != "Y":
            raise SystemExit("Startup requires ACCEPT_EULA=Y for the Service Bus emulator and SQL Server terms.")
        print("Starting the Billing Compose stack...", flush=True)
        subprocess.run([RUNTIME, "compose", "-f", COMPOSE, "up", "-d", "--pull", "missing"],
                       check=True, timeout=300)
    print("Waiting for Billing topology, SQL Server and Azurite...", flush=True)
    deadline = time.monotonic() + int(timeout)
    while time.monotonic() < deadline:
        if ready():
            print("Billing stack ready.", flush=True)
            return
        time.sleep(2)
    raise SystemExit(f"Billing readiness timed out. Check {RUNTIME} compose -f {COMPOSE} ps and emulator logs.")


def offline_filter():
    exclusions = ["Category!=LiveAzureServiceBus"]
    for project, suites in SUITES.items():
        exclusions.extend(f"FullyQualifiedName!~{project}.{suite}." for suite in suites)
    return "&".join(exclusions)


def verify(project, suites, report):
    if not report.is_file():
        raise SystemExit(f"Missing test report for {project.name}")
    results = ET.parse(report).findall(".//{*}UnitTestResult")
    passed = set()
    for result in results:
        name = result.get("testName")
        if result.get("outcome") != "Passed":
            raise SystemExit(f"Required test did not pass: {name}")
        passed.add(name)
    require_cases(project, suites, passed)


def require_cases(project, suites, passed):
    for suite, source in suites.items():
        # These fixtures use parameterless infrastructure facts. Check names so a
        # new passing case cannot conceal a missing or undiscovered case.
        methods = re.findall(r"\[(?:SqlServer|AzureStorage|(?:SqlBacked)?ServiceBusEmulator)Fact\]\s+public (?:async )?Task (\w+)\(",
                             (project / source).read_text())
        expected = {f"{project.name}.{suite}.{method}" for method in methods}
        if not expected or expected - passed:
            raise SystemExit(f"Missing required tests for {suite}: {sorted(expected - passed)}")
        print(f"Verified {len(expected)} tests in {suite}.", flush=True)


def main(solution=False):
    ensure_stack()
    with tempfile.TemporaryDirectory(prefix="minibus-integration-") as directory:
        if solution:
            subprocess.run(["dotnet", "test", "MiniBus.sln", "-m:1",
                            "--results-directory", directory, "--logger", "trx"], check=True)
            # The full run includes opt-in Azure skips. Require every local fixture to pass.
            passed = {result.get("testName") for report in Path(directory).glob("*.trx")
                      for result in ET.parse(report).findall(".//{*}UnitTestResult")
                      if result.get("outcome") == "Passed"}
            for name, suites in SUITES.items():
                require_cases(Path("tests") / name, suites, passed)
            return

        for name, suites in SUITES.items():
            project = Path("tests") / name
            selection = "|".join(f"FullyQualifiedName~{suite}" for suite in suites)
            report = Path(directory) / f"{name}.trx"
            subprocess.run(["dotnet", "test", str(project), "--filter", selection,
                            "--results-directory", directory, "--logger", f"trx;LogFileName={report.name}"],
                           check=True)
            verify(project, suites, report)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--offline-filter", action="store_true", help="Print the VSTest filter without starting services")
    mode.add_argument("--solution", action="store_true", help="Run the full solution after checking local services")
    args = parser.parse_args()
    try:
        if args.offline_filter:
            print(offline_filter())
        else:
            main(solution=args.solution)
    except (subprocess.CalledProcessError, subprocess.TimeoutExpired) as error:
        raise SystemExit(str(error)) from None
