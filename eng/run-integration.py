"""Start the Billing dependencies and require all local infrastructure tests to pass."""

import argparse
import json
import os
import re
import secrets
import shutil
import signal
import socket
import subprocess
import sys
import time
import uuid
import xml.etree.ElementTree as ET
from contextlib import ExitStack, contextmanager
from pathlib import Path

from verification_process import launch_owned, stop_owned, wait_owned
from verification_report import temporary_workspace, report as evidence

RUNTIME = os.environ.get("MINIBUS_CONTAINER_RUNTIME") or "podman"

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


def validate_runtime():
    if RUNTIME not in ("docker", "podman"):
        raise SystemExit("MINIBUS_CONTAINER_RUNTIME must be podman or docker.")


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
        for port in (5672, 5300, 14333, 10000):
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
ASPIRE_FUNCTIONS = ("Billing", "Inventory", "Dispatcher")
ASPIRE_EXTRA = (*ASPIRE_FUNCTIONS, "Tooling", "Dashboard", "Otlp", "Resources")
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
    if RUNTIME == "docker" or sys.platform == "win32":
        return [RUNTIME]
    if sys.platform == "darwin":
        path = probe("podman", "machine", "inspect", "--format", "{{.ConnectionInfo.PodmanSocket.Path}}")
        if not path:
            return None
        host = "unix://" + path
    else:
        directory = os.environ.get("XDG_RUNTIME_DIR") or f"/run/user/{os.getuid()}"
        host = os.environ.get("DOCKER_HOST") or f"unix://{directory}/podman/podman.sock"
    return ["podman", "--url", host]


def windows_podman_host():
    path = probe("podman", "machine", "inspect", "--format", "{{.ConnectionInfo.PodmanPipe.Path}}")
    pipe = (path or "").replace("\\", "/")
    if re.fullmatch(r"//\./pipe/[^/]+", pipe):
        return "npipe://" + pipe
    return None


def configure_local():
    client = runtime_client()
    if not client or not shutil.which("dotnet"):
        raise SystemExit("Check the container runtime and .NET SDK. Run preflight for details.")
    if RUNTIME == "podman" and len(client) == 3:
        os.environ["DOCKER_HOST"] = client[-1]
        if sys.platform == "darwin":
            os.environ.update(TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE="/var/run/docker.sock",
                              TESTCONTAINERS_RYUK_DISABLED="true")
    subprocess.run([*client, "info"], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if RUNTIME == "docker":
        subprocess.run(["docker", "compose", "version"], check=True)

    # Never point local tests at inherited broker, database or storage targets.
    for key in ("SERVICEBUS_EMULATOR_CONNECTION_STRING", "SQLSERVER_TEST_CONNECTION_STRING",
                "AZURE_STORAGE_TEST_CONNECTION_STRING", "AZURE_SERVICEBUS_CONNECTION_STRING",
                "ISOLATED_NAME", "ISOLATED_SQL", "PORT_5672", "PORT_5300", "PORT_10000",
                "PORT_10001", "PORT_10002"):
        os.environ.pop("MINIBUS_" + key, None)
    os.environ.update(MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS="false", MINIBUS_BILLING_SQL_PORT="14333",
                      PODMAN_COMPOSE_WARNING_LOGS="false")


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
    return 5672 not in ports.values() or topology_ready(name, output)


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
            print(image, summary, f"- reusable by {owner}. Stop {owner} services before starting {other} on default ports.")
        else:
            blocked.update(owners)
            reason = "unverified listener" if not active else "/".join(active) + " unready or wrong mapping"
            print(image, summary, "-", reason, "- check container health, topology and port owners before retrying.")

    consumer_ports = []
    for port, label in APP_PORTS.items():
        state = port_state(port)
        print(label, port, state)
        if state != "free":
            blocked.add("Aspire")
            print(f"Free port {port} before launching Aspire on default ports.")
            if port in (7071, 7072):
                blocked.add("Billing")
                consumer_ports.append(str(port))

    conflict = None
    if consumer_ports:
        conflict = "Check for competing consumers on " + ", ".join(consumer_ports)
        print(conflict + ". Stop sample consumers before running shared broker tests.")

    return blocked, billing_count, conflict


def readiness_timeout():
    value = os.environ.get("MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS", "180")
    try:
        return int(value) if value.isdecimal() else 0
    except ValueError:
        return 0


def isolated_readiness(label, checks, extra=()):
    missing = [requirement for requirement, available in checks if not available]
    try:
        allocate_ports(extra)
    except OSError:
        missing.append("loopback ports unavailable")
    reason = ", ".join(missing) or None
    evidence.record(label, "blocked" if missing else "passed", reason)
    print(label, "blocked - " + reason if missing else "ready")


def preflight():
    client = runtime_client()

    def output(*args):
        return probe(*client, *args) if client else None

    # Running from the repository root applies the SDK selection in global.json.
    sdk = bool(probe("dotnet", "--version"))
    python = sys.version_info >= (3, 8)
    functions = bool(shutil.which("func"))
    api = output("info") is not None
    names = output("ps", "--format", "{{.Names}}") if api else None
    runtime = names is not None
    running_names = set((names or "").splitlines())
    compose = probe(RUNTIME, "compose", "version") is not None
    for label, ok, fix in (
        ("Python", python, "Install Python 3.8+."),
        (".NET SDK", sdk, "Install an SDK matching global.json."),
        (RUNTIME, runtime, f"Install or start {RUNTIME} and check its API socket."),
        ("Compose", compose, f"Check {RUNTIME} compose version and install a Compose provider."),
        ("Functions", functions, "Install Azure Functions Core Tools for Aspire."),
    ):
        evidence.record(label, "passed" if ok else "blocked", None if ok else fix)
        print(label, "ready" if ok else "blocked - " + fix)

    blocked, billing_count, conflict = check_ports(running_names, output)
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
    if sys.platform == "win32" and not os.environ.get("MSSQL_SA_PASSWORD"):
        blocked.add("Billing")
        print("Set MSSQL_SA_PASSWORD for shared Billing on Windows or use --isolated.")
    if sys.platform == "win32" and RUNTIME == "podman" and runtime and not windows_podman_host():
        blocked.add("Billing")
        print("Check the Podman machine pipe for shared Testcontainers or use --isolated.")
    integration = python and sdk and runtime and "Billing" not in blocked
    reason = conflict or "Check Billing tools, ports, readiness and startup settings"
    print("Local integration (shared Billing prerequisite)", "ready" if integration else "blocked")
    if integration:
        print("  SQL Server and Azurite Testcontainers prerequisites ready (image pulls unchecked)")
    for suites in SUITES.values():
        for suite in suites:
            evidence.record(suite, "passed" if integration else "blocked",
                            None if integration else reason)
            print(" ", suite, "ready" if integration else "blocked")
    evidence.record("LiveAzureServiceBus", "excluded", "Disabled by local runner")
    print("Live Azure Service Bus skipped (disabled by the local runner)")
    aspire = sdk and runtime and functions and "Aspire" not in blocked
    evidence.record("Aspire", "passed" if aspire else "blocked",
                    None if aspire else "Check Aspire tools and port ownership")
    print("Aspire launch", "ready" if aspire else "blocked",
          "- use ACCEPT_EULA=Y only if you accept the container terms.")

    common = [
        ("ACCEPT_EULA=Y only if you accept the container terms", os.environ.get("ACCEPT_EULA") == "Y"),
        ("Python 3.8+", python),
        (".NET SDK", sdk),
    ]
    isolated_readiness("Isolated integration", [
        *common,
        (f"{RUNTIME} API", api),
        ("Compose", compose),
        ("MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS must be positive", readiness_timeout()),
    ])
    # Aspire uses the default CLI connection, independent of the Podman API socket.
    cli = api if RUNTIME == "docker" else probe(RUNTIME, "info") is not None
    isolated_readiness("Isolated Aspire", [
        *common,
        (f"{RUNTIME} CLI", cli),
        ("Functions Core Tools", functions),
    ], ASPIRE_EXTRA)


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
    verify_results(project, suites, ET.parse(report).findall(".//{*}UnitTestResult"))


def verify_results(project, suites, results):
    passed = set()
    for result in results:
        name = result.get("testName")
        if result.get("outcome") != "Passed":
            raise SystemExit(f"Required test did not pass: {name}")
        passed.add(name)
    require_cases(project, suites, passed)


def expected_cases(project, suite, source):
    # These fixtures use parameterless infrastructure facts. Check names so a
    # new passing case cannot conceal a missing or undiscovered case.
    methods = re.findall(r"\[(?:SqlServer|AzureStorage|(?:SqlBacked)?ServiceBusEmulator)Fact\]\s+public (?:async )?Task (\w+)\(",
                         (project / source).read_text())
    return {f"{project.name}.{suite}.{method}" for method in methods}


def require_cases(project, suites, passed):
    for suite, source in suites.items():
        expected = expected_cases(project, suite, source)
        if not expected or expected - passed:
            raise SystemExit(f"Missing required tests for {suite}: {sorted(expected - passed)}")
        print(f"Verified {len(expected)} tests in {suite}.", flush=True)


def allocate_ports(extra=(), *, services=SERVICES):
    # Keep every reservation until the full set is distinct.
    ports = {}
    with ExitStack() as reservations:
        targets = [target for _, mappings in services.values() for target in mappings.values()]
        for target in [*targets, *extra]:
            sock = reservations.enter_context(socket.socket())
            sock.bind(("127.0.0.1", 0))
            ports[target] = sock.getsockname()[1]
    return ports


def sql_settings(ports, password):
    sql = (f"Server=127.0.0.1,{ports[1433]};Database=master;User Id=sa;"
           f"Password={password};TrustServerCertificate=True;Encrypt=False")
    return {"MINIBUS_ISOLATED_SQL": sql, "MINIBUS_SQLSERVER_TEST_CONNECTION_STRING": sql}


def isolated_settings(ports, password):
    # Azurite's public development account, with explicit non-default endpoints.
    storage = ("DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;"
               "AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;")
    for service, target in (("Blob", 10000), ("Queue", 10001), ("Table", 10002)):
        storage += f"{service}Endpoint=http://127.0.0.1:{ports[target]}/devstoreaccount1;"
    return {
        **sql_settings(ports, password),
        "MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING": storage,
        "MINIBUS_PORT_5300": str(ports[5300]),
        "MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING": (
            f"Endpoint=sb://localhost:{ports[5672]};SharedAccessKeyName=RootManageSharedAccessKey;"
            "SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"),
    }


def isolated_ready(project, ports, services=SERVICES):
    states = {port: port_state(port) for port in ports.values()}
    for service, (image, targets) in services.items():
        name = service.replace("minibus-billing", project)
        mappings = {ports[target]: target for target in targets.values()}
        if not service_ready(name, image, mappings, states, container_output):
            return False
    return True


def run_command(command, env, timeout=None):
    if env is None:
        subprocess.run(command, check=True)
        return

    # Podman Compose and dotnet spawn children. Stop their whole group before teardown.
    with launch_owned(command, env=env) as process:
        try:
            code = wait_owned(process, timeout)
        except BaseException:
            try:
                stop_owned(process)
            except (OSError, subprocess.SubprocessError):
                print("Could not stop the verification process tree.", file=sys.stderr)
            raise
        if code:
            raise subprocess.CalledProcessError(code, command)


def desktop_billing():
    if RUNTIME != "docker" or probe("docker", "info", "--format", "{{.OSType}} {{.OperatingSystem}}") != "linux Docker Desktop":
        raise OSError("Use Docker Desktop with Linux containers.")
    snapshot = probe("docker", "inspect", "--format", "{{.Id}} {{.State.StartedAt}}", *CONTAINERS)
    if not snapshot or len(snapshot.splitlines()) != len(CONTAINERS):
        raise OSError("Start the shared Billing stack before checking isolation.")

    def docker_output(*args):
        return probe("docker", *args)

    for name, (image, ports) in SERVICES.items():
        states = {port: port_state(port) for port in ports}
        if not service_ready(name, image, ports, states, docker_output):
            raise OSError(f"Shared Billing service unavailable: {name}")
    return snapshot


def verify_desktop_cleanup(project, baseline):
    label = "label=com.docker.compose.project=" + project
    for resource, flags in (("container", "-aq"), ("network", "-q"), ("volume", "-q")):
        remaining = probe("docker", resource, "ls", flags, "--filter", label)
        if remaining != "":
            raise OSError(f"Could not confirm removal of project {resource} resources.")
    if desktop_billing() != baseline:
        raise OSError("Shared Billing containers changed or restarted.")
    print("Docker Desktop isolation verified. Shared Billing remained ready without restarts.")


@contextmanager
def isolated_stack(verify_desktop=False, *, sql=False):
    if os.environ.get("ACCEPT_EULA") != "Y":
        terms = "SQL Server" if sql else "SQL Server and the Service Bus emulator"
        raise SystemExit(f"Isolated startup requires ACCEPT_EULA=Y for {terms}.")
    timeout = readiness_timeout()
    if not timeout:
        raise SystemExit("Set MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS to a positive integer.")
    if verify_desktop:
        with evidence.stage("Docker Desktop baseline", "blocked", "Check Linux engine and shared Billing"):
            baseline = desktop_billing()
    project = "minibus-test-" + uuid.uuid4().hex
    services = {EMULATOR + "-sql": SERVICES[EMULATOR + "-sql"]} if sql else SERVICES
    ports = allocate_ports(services=services)
    password = "Mb1!" + secrets.token_hex(16)
    env = dict(os.environ, MINIBUS_ISOLATED_NAME=project, MSSQL_SA_PASSWORD=password)
    for target, port in ports.items():
        key = "MINIBUS_BILLING_SQL_PORT" if target == 1433 else f"MINIBUS_PORT_{target}"
        env[key] = str(port)
    compose = [RUNTIME, "compose", "-p", project, "-f", "eng/compose.sql.yaml" if sql else COMPOSE]
    print(f"Starting {project} on host ports {ports}", flush=True)

    def cancel(signum, frame):
        raise SystemExit(128 + signum)

    previous = {sig: signal.signal(sig, cancel) for sig in (signal.SIGINT, signal.SIGTERM)}
    try:
        run_command([*compose, "up", "-d", "--pull", "missing"], env, timeout=300)
        deadline = time.monotonic() + timeout
        while not isolated_ready(project, ports, services):
            if time.monotonic() >= deadline:
                raise SystemExit(f"Isolated readiness timed out for {project}.")
            time.sleep(2)
        print("Isolated SQL Server ready." if sql else "Isolated Billing stack ready.", flush=True)
        settings = sql_settings if sql else isolated_settings
        tests = dict(os.environ, MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS="false", **settings(ports, password))
        tests.pop("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING", None)
        yield tests
    finally:
        failed = sys.exc_info()[0] is not None
        for sig in previous:
            signal.signal(sig, signal.SIG_IGN)
        try:
            with evidence.teardown():
                subprocess.run([*compose, "down", "--volumes"], env=env, check=True, timeout=120)
                if verify_desktop:
                    verify_desktop_cleanup(project, baseline)
        except (OSError, subprocess.SubprocessError):
            print(f"Cleanup failed for {project}. Check project resources and shared Billing.", file=sys.stderr)
            if not failed:
                raise
        finally:
            for sig, handler in previous.items():
                signal.signal(sig, handler)


def record_results(projects, results, solution, required):
    groups = {f"{Path(project).name}.{suite}.": suite for project, suites in projects.items() for suite in suites}
    cases = {suite: [] for suite in groups.values()}
    if solution:
        for path in Path("tests/MiniBus.AzureServiceBus.IntegrationTests").glob("*Tests.cs"):
            if "[LiveServiceBusFact]" in path.read_text():
                groups[f"{path.parent.name}.{path.stem}."] = "LiveAzureServiceBus"
        # Match specific fixtures first. Only emit repository project names, never TRX labels.
        for project in sorted(Path("tests").glob("MiniBus.*/*.csproj")):
            groups[project.stem + "."] = project.stem
    for result in results:
        name = result.get("testName", "")
        suite = next((label for prefix, label in groups.items() if name.startswith(prefix)), "Other tests")
        cases.setdefault(suite, []).append(result)

    for suite, rows in cases.items():
        counts = dict(passed=0, failed=0, skipped=0)
        seconds = 0
        for row in rows:
            key = {"Passed": "passed", "NotExecuted": "skipped"}.get(row.get("outcome"), "failed")
            counts[key] += 1
            duration = row.get("duration", "")
            match = re.fullmatch(r"(?:(\d+)\.)?(\d+):(\d+):(\d+(?:\.\d+)?)", duration)
            if match:
                days, hours, minutes, fraction = match.groups()
                seconds += int(days or 0) * 86400 + int(hours) * 3600 + int(minutes) * 60 + float(fraction)
        outcome, reason = "passed", None
        if not rows:
            outcome, reason = "failed", "No test results"
        elif counts["failed"]:
            outcome, reason = "failed", "Test failure"
        elif suite in required and (not required[suite] or required[suite] - {row.get("testName") for row in rows}):
            outcome, reason = "failed", "Required cases missing"
        elif counts["skipped"]:
            reason = "Test runner reported skipped cases"
            if counts["skipped"] == len(rows):
                outcome = "skipped"
            elif not solution or suite in required:
                outcome = "failed"
                reason = "Required cases skipped"
        evidence.record(suite, outcome, reason, round(seconds, 6), counts)


def test_projects(projects, directory, env, solution, selected=None):
    required = selected or {suite: expected_cases(Path("tests") / project, suite, source)
                            for project, suites in projects.items() for suite, source in suites.items()}
    command = ["dotnet", "test"]
    if solution:
        command.extend(["MiniBus.sln", "-m:1"])
        logger = "trx"
    else:
        name, suites = next(iter(projects.items()))
        selection = "|".join(f"FullyQualifiedName~{suite}" for suite in suites)
        if selected:
            selection = "|".join(f"FullyQualifiedName={case}" for cases in selected.values() for case in sorted(cases))
        command.extend([str(Path("tests") / name), "--filter", selection])
        logger = f"trx;LogFileName={name}.trx"

    results = []
    try:
        run_command([*command, "--results-directory", directory, "--logger", logger], env)
    finally:
        # A nonzero dotnet exit can still leave useful partial results.
        failed = sys.exc_info()[0] is not None
        paths = Path(directory).glob("*.trx") if solution else [Path(directory) / f"{name}.trx"]
        if not solution and not failed and not paths[0].is_file():
            raise SystemExit(f"Missing test report for {name}")
        for path in paths:
            try:
                results.extend(ET.parse(path).findall(".//{*}UnitTestResult"))
            except (OSError, ET.ParseError, LookupError):
                if not failed:
                    raise
                evidence.record("TRX", "failed", "Unreadable test results")
        if evidence.path:
            try:
                record_results(projects, results, solution, required)
            except (OSError, ValueError, OverflowError):
                if not failed:
                    raise
                evidence.record("TRX", "failed", "Could not summarize test results")

    if selected:
        observed = {row.get("testName") for row in results}
        expected = set().union(*selected.values())
        if observed != expected or any(row.get("outcome") != "Passed" for row in results):
            raise SystemExit("Selected SQL tests were missing, unexpected, skipped or failed.")
        print(f"Verified {len(expected)} SQL tests in {name}.", flush=True)
        return
    if not solution:
        verify_results(Path("tests") / name, suites, results)
        return
    passed = {result.get("testName") for result in results if result.get("outcome") == "Passed"}
    for name, suites in projects.items():
        require_cases(Path("tests") / name, suites, passed)


SQL_SUITES = {"SqlBackedReferenceSolutionAcceptanceTests", "SqlServerIntegrationTests",
              "SqlMiniBusToolingReaderIntegrationTests"}


def select_sql(match):
    if match is not None and not match.strip():
        raise SystemExit("Supply a nonempty SQL test name substring.")
    selected = {}
    for project, suites in SUITES.items():
        for suite, source in suites.items():
            if suite not in SQL_SUITES:
                continue
            cases = expected_cases(Path("tests") / project, suite, source)
            if not cases:
                raise SystemExit(f"No SQL facts discovered in {suite}")
            if match is not None:
                cases = {case for case in cases if match.casefold() in case.casefold()}
            if cases:
                selected[suite] = cases
    if match is None and selected.keys() != SQL_SUITES:
        raise SystemExit("Missing required SQL fixture registration.")
    if not selected:
        raise SystemExit("No SQL facts matched the filter.")
    return selected


def main(solution=False, isolated=False, verify_desktop=False, sql=False, match=None):
    selected = None
    if sql:
        with evidence.stage("SQL selection", reason="No matching SQL tests"):
            selected = select_sql(match)
    projects = {}
    for name, suites in SUITES.items():
        for suite, source in suites.items():
            if sql and suite not in selected:
                evidence.record(suite, "excluded", "Outside SQL selection", counts=dict(passed=0, failed=0, skipped=0))
                continue
            projects.setdefault(name, {})[suite] = source
            evidence.record(suite, "blocked", "Prerequisites or earlier tests did not complete",
                            counts=dict(passed=0, failed=0, skipped=0))
    if not solution:
        evidence.record("Other tests", "excluded", "Focused integration selection",
                        counts=dict(passed=0, failed=0, skipped=0))
        evidence.record("LiveAzureServiceBus", "excluded", "Disabled by local runner",
                        counts=dict(passed=0, failed=0, skipped=0))
    with ExitStack() as stack:
        label = "SQL Server" if sql else "Billing"
        with evidence.stage(label, "blocked", f"Check runtime, license acceptance and {label} readiness"):
            if isolated or sql:
                env = stack.enter_context(isolated_stack(verify_desktop, sql=sql))
            else:
                from billing_credentials import local_password
                os.environ["MSSQL_SA_PASSWORD"] = local_password()
                env = None
                if sys.platform == "win32" and RUNTIME == "podman":
                    host = windows_podman_host()
                    if not host:
                        raise SystemExit("Check the Podman machine pipe for shared Testcontainers or use --isolated.")
                    env = dict(os.environ, DOCKER_HOST=host)
                ensure_stack()
        batches = [projects] if solution else [{name: suites} for name, suites in projects.items()]
        for batch in batches:
            label = "Solution" if solution else next(iter(batch))
            with evidence.stage(label, reason="Test command failed or required cases did not pass"), \
                    temporary_workspace(prefix="minibus-integration-") as directory:
                cases = {suite: selected[suite] for suite in batch[label]} if sql else None
                test_projects(batch, directory, env, solution, cases)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--offline-filter", action="store_true", help="Print the VSTest filter without starting services")
    mode.add_argument("--preflight", action="store_true", help="Report local prerequisites without starting anything")
    mode.add_argument("--sql", action="store_true", help="Run SQL fixtures on an isolated SQL Server")
    parser.add_argument("--filter", help="Literal SQL test name substring")
    mode.add_argument("--solution", action="store_true", help="Run the full solution after checking local services")
    parser.add_argument("--isolated", action="store_true", help="Use a disposable local stack on free ports")
    parser.add_argument("--verify-desktop", action="store_true", help="Verify Docker Desktop isolation")
    args = parser.parse_args()
    if args.filter is not None and not args.sql:
        parser.error("--filter requires --sql")
    if args.sql and (args.isolated or args.verify_desktop):
        parser.error("--sql already runs in isolation")
    if args.verify_desktop and not args.isolated:
        parser.error("--verify-desktop requires --isolated")
    if args.isolated and (args.preflight or args.offline_filter):
        parser.error("--isolated requires a test run")
    if os.environ.get("MINIBUS_VERIFICATION_REPORT"):
        os.environ["MINIBUS_VERIFICATION_REPORT"] = str(Path(os.environ["MINIBUS_VERIFICATION_REPORT"]).absolute())
    os.chdir(Path(__file__).resolve().parents[1])
    try:
        if args.preflight:
            with evidence.run("preflight"), evidence.stage("Probe prerequisites"):
                validate_runtime()
                preflight()
        elif args.offline_filter:
            print(offline_filter())
        else:
            with evidence.run("sql" if args.sql else "solution" if args.solution else "integration"):
                with evidence.stage("Runtime", "blocked", "Check runtime, Compose and required commands"):
                    validate_runtime()
                    configure_local()
                main(solution=args.solution, isolated=args.isolated, verify_desktop=args.verify_desktop,
                     sql=args.sql, match=args.filter)
    except subprocess.CalledProcessError as error:
        raise SystemExit(error.returncode) from None
    except subprocess.TimeoutExpired as error:
        raise SystemExit(str(error)) from None
