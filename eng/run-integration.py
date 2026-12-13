"""Start the Billing dependencies and require all local infrastructure tests to pass."""

import argparse
import json
import os
import re
import shutil
import socket
import sys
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


def topology_ready(emulator, output):
    # Docker exposes StartedAt as an RFC3339 string, Podman as a time object.
    timestamp = "{{.State.StartedAt}}" if RUNTIME == "docker" else "{{.State.StartedAt.Unix}}"
    started = output("inspect", "--format", timestamp, emulator)
    if not started or started == "<no value>":
        return False
    logs = output("logs", "--since", started, emulator) or ""
    return "User defined entities created for SB Emulator" in logs and "Emulator Service is Successfully Up!" in logs


def ready():
    if not running() or not topology_ready(EMULATOR, container_output):
        return False
    try:
        for port in (5672, 14333, 10000):
            with socket.create_connection(("localhost", port), timeout=1):
                pass
    except OSError:
        return False
    return True


# Host to container TCP ports in Billing Compose and the default AppHost.
SERVICES = {
    EMULATOR: ("azure-messaging/servicebus-emulator", {5672: 5672, 5300: 5300}),
    EMULATOR + "-sql": ("mssql/server", {14333: 1433}),
    "minibus-billing-functions-storage": ("azure-storage/azurite", {p: p for p in (10000, 10001, 10002)}),
}
APP_PORTS = {7071: "Billing", 7072: "Inventory", 7073: "Dispatcher",
             17210: "Dashboard HTTPS", 15089: "Dashboard HTTP", 21011: "OTLP", 22135: "Resource service"}


def probe(*args):
    # Neither command output nor exceptions are safe to include in a report.
    try:
        result = subprocess.run(args, capture_output=True, timeout=10)
        if result.returncode == 0:
            return result.stdout.decode(errors="replace").strip()
    except (OSError, subprocess.TimeoutExpired):
        pass
    return None


def runtime_client():
    if not shutil.which(RUNTIME):
        return None
    if RUNTIME == "docker":
        return ["docker"]
    if sys.platform == "darwin":
        path = probe("podman", "machine", "inspect", "--format", "{{.ConnectionInfo.PodmanSocket.Path}}")
        if not path:
            return None
        host = "unix://" + path
    else:
        directory = os.environ.get("XDG_RUNTIME_DIR") or f"/run/user/{os.getuid()}"
        host = os.environ.get("DOCKER_HOST") or f"unix://{directory}/podman/podman.sock"
    return ["podman", "--url", host]


def port_state(port):
    try:
        with socket.create_connection(("localhost", port), timeout=1):
            return "listening"
    except OSError:
        # A failed connection alone is insufficient evidence that a port is free.
        try:
            with socket.socket() as sock:
                sock.bind(("", port))
            return "free"
        except OSError:
            return "unavailable"


def service_ready(name, image, ports, states, output):
    fields = ("{{.Config.Image}} {{.State.Running}} {{json .NetworkSettings.Ports}} "
              "{{if .State.Health}}{{.State.Health.Status}}{{end}}")
    description = output("inspect", "--format", fields, name)
    if not description:
        return False
    try:
        actual, running_state, details = description.split(" ", 2)
        mappings, end = json.JSONDecoder().raw_decode(details)
        if actual.split(":")[0] != "mcr.microsoft.com/" + image or running_state != "true":
            return False
        if details[end:].strip() not in ("", "healthy"):
            return False
        for host, target in ports.items():
            bindings = mappings.get(f"{target}/tcp") or []
            if states[host] != "listening" or not any(
                binding["HostPort"] == str(host) and binding.get("HostIp", binding.get("HostIP"))
                in ("", "0.0.0.0", "127.0.0.1", "::", "::1") for binding in bindings
            ):
                return False
    except (AttributeError, KeyError, TypeError, ValueError):
        return False
    return 5672 not in ports or topology_ready(name, output)


def check_ports(running_names, output):
    states = {port: port_state(port) for _, ports in SERVICES.values() for port in ports}
    blocked = set()
    billing_count = 0
    for service, (image, ports) in SERVICES.items():
        owners = {"Billing": service, "Aspire": service.replace("minibus-", "minibus-aspire-")}
        active = [owner for owner, name in owners.items() if name in running_names]
        summary = ", ".join(f"{port} {states[port]}" for port in ports)
        if not active and all(states[p] == "free" for p in ports):
            print(image, summary)
        elif len(active) == 1 and service_ready(owners[active[0]], image, ports, states, output):
            owner = active[0]
            if owner == "Billing":
                billing_count += 1
            other = "Aspire" if owner == "Billing" else "Billing"
            blocked.add(other)
            print(image, summary, f"- reusable by {owner}. Stop {owner} services before starting {other}.")
        else:
            blocked.update(owners)
            reason = "unverified listener" if not active else "/".join(active) + " unready or wrong mapping"
            print(image, summary, "-", reason, "- check container health, topology and port owners before retrying.")

    for port, label in APP_PORTS.items():
        state = port_state(port)
        print(label, port, state)
        if state != "free":
            blocked.add("Aspire")
            print(f"Free port {port} before launching Aspire.")
            if port in (7071, 7072):
                blocked.add("Billing")
                print("Stop sample consumers before running broker tests.")

    return blocked, billing_count


def readiness_timeout():
    value = os.environ.get("MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS", "180")
    try:
        return int(value) if value.isdecimal() else 0
    except ValueError:
        return 0


def preflight():
    client = runtime_client()

    def output(*args):
        return probe(*client, *args) if client else None

    # Running from the repository root applies the SDK selection in global.json.
    sdk = bool(probe("dotnet", "--version"))
    python = sys.version_info >= (3, 8)
    functions = bool(shutil.which("func"))
    names = output("ps", "--format", "{{.Names}}") if output("info") is not None else None
    runtime = names is not None
    running_names = set((names or "").splitlines())
    compose = runtime and probe(RUNTIME, "compose", "version") is not None
    for label, ok, fix in (
        ("Python", python, "Install Python 3.8+."),
        (".NET SDK", sdk, "Install an SDK matching global.json."),
        (RUNTIME, runtime, f"Install or start {RUNTIME} and check its API socket."),
        ("Compose", compose, f"Check {RUNTIME} compose version and install a Compose provider."),
        ("Functions", functions, "Install Azure Functions Core Tools for Aspire."),
    ):
        print(label, "ready" if ok else "blocked - " + fix)

    blocked, billing_count = check_ports(running_names, output)
    # The Docker entry point always checks Compose, even when reusing Billing.
    if RUNTIME == "docker" and not compose:
        blocked.add("Billing")
    if billing_count < len(SERVICES):
        if not compose or os.environ.get("ACCEPT_EULA") != "Y":
            blocked.add("Billing")
        print("Billing startup needs Compose and ACCEPT_EULA=Y if you accept the SQL Server and emulator terms.")
    if not readiness_timeout():
        blocked.add("Billing")
        print("Set MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS to a positive integer.")
    integration = python and sdk and runtime and "Billing" not in blocked
    print("Local integration (shared Billing prerequisite)")
    if sdk and runtime:
        print("  SQL Server and Azurite Testcontainers prerequisites ready (image pulls unchecked)")
    for suites in SUITES.values():
        for suite in suites:
            print(" ", suite, "ready" if integration else "blocked")
    print("Live Azure Service Bus skipped (disabled by the local runner)")
    aspire = sdk and runtime and functions and "Aspire" not in blocked
    print("Aspire launch", "ready" if aspire else "blocked",
          "- use ACCEPT_EULA=Y only if you accept the container terms.")


def ensure_stack():
    timeout = readiness_timeout()
    if not timeout:
        raise SystemExit("Set MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS to a positive integer.")
    if not running():
        if os.environ.get("ACCEPT_EULA") != "Y":
            raise SystemExit("Startup requires ACCEPT_EULA=Y for the Service Bus emulator and SQL Server terms.")
        print("Starting the Billing Compose stack...", flush=True)
        subprocess.run([RUNTIME, "compose", "-f", COMPOSE, "up", "-d", "--pull", "missing"],
                       check=True, timeout=300)
    print("Waiting for Billing topology, SQL Server and Azurite...", flush=True)
    deadline = time.monotonic() + timeout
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
    mode.add_argument("--preflight", action="store_true", help="Report local prerequisites without starting anything")
    mode.add_argument("--solution", action="store_true", help="Run the full solution after checking local services")
    args = parser.parse_args()
    try:
        if args.preflight:
            preflight()
        elif args.offline_filter:
            print(offline_filter())
        else:
            main(solution=args.solution)
    except (subprocess.CalledProcessError, subprocess.TimeoutExpired) as error:
        raise SystemExit(str(error)) from None
