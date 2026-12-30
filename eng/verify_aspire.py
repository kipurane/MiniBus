"""Build and verify the isolated Aspire Billing workflow on the local container runtime."""

import http.client
import json
import os
import re
import runpy
import secrets
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
import time
import uuid
from pathlib import Path

from verification_process import launch_owned, stop_owned
from verification_report import temporary_workspace, report

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "samples/MiniBus.Samples.AppHost"
SEED = ROOT / "samples/MiniBus.Samples.Billing.FunctionApp/bin/Debug/net10.0/MiniBus.Samples.Billing.FunctionApp.dll"
runner = runpy.run_path(str(ROOT / "eng/run-integration.py"))
INFRA = {"Sql": 1433, "Amqp": 5672, "EmulatorHttp": 5300, "Blob": 10000, "Queue": 10001, "Table": 10002}
FUNCTIONS = runner["ASPIRE_FUNCTIONS"]
EXTRA = runner["ASPIRE_EXTRA"]


def environment(name, ports):
    password = "Mb1!" + secrets.token_hex(16)
    settings = runner["isolated_settings"](ports, password)
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(
        ("ASPIRE_", "APPHOST__", "ASPNETCORE_", "PARAMETERS__", "MINIBUS_", "SHOWCASE", "PORTS__", "AZUREWEBJOBS",
         "BILLING", "INVENTORYRESERVATIONS", "SERVICEBUS"))}
    env.update(MiniBusVerification=name, ASPIRE_CONTAINER_RUNTIME=runner["RUNTIME"],
               ASPIRE_ALLOW_UNSECURED_TRANSPORT="true", DOTNET_ENVIRONMENT="Development",
               ASPNETCORE_URLS=f'http://localhost:{ports["Dashboard"]}',
               ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL=f'http://localhost:{ports["Otlp"]}',
               ASPIRE_RESOURCE_SERVICE_ENDPOINT_URL=f'http://localhost:{ports["Resources"]}')
    env.update({f"Ports__{key}": str(ports[target]) for key, target in INFRA.items()})
    env.update({f"Ports__{key}": str(ports[key]) for key in (*FUNCTIONS, "Tooling")})
    env.update({"Parameters__mssql-sa-password": password,
                "Parameters__billing-sql": settings["MINIBUS_ISOLATED_SQL"],
                "Parameters__servicebus-connection-string": settings["MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING"],
                "Parameters__billing-sql-schema": "MiniBus",
                "Parameters__billing-outbox-dispatch-schedule": "*/5 * * * * *"})
    return env


def request(port, path="/"):
    connection = http.client.HTTPConnection("127.0.0.1", port, timeout=2)
    try:
        connection.request("GET", path)
        response = connection.getresponse()
        if path == "/":
            return response.status == 200 or (response.status in (302, 307) and
                                              "login" in response.getheader("Location", "").lower())
        if response.status == 200:
            rows = json.loads(response.read())
            if isinstance(rows, list) and all(isinstance(row, dict) for row in rows):
                return rows
    except (OSError, http.client.HTTPException, ValueError):
        pass
    finally:
        connection.close()
    return None


def records(ports):
    return [request(ports["Tooling"], "/api/tooling/" + table) for table in ("inbox", "outbox", "sagas")]


def missing_effects(rows, invoice, message, reservations):
    inbox, outbox, sagas = rows
    if None in rows:
        return ["SQL tooling"]
    received = {row.get("messageId") for row in inbox}
    sent = {row.get("messageType"): row.get("outgoingMessageId") for row in outbox
            if row.get("incomingMessageId") == message and row.get("dispatchedUtc")}
    event = sent.get("billing.invoice-created")
    checks = {
        "Billing inbox": message in received,
        "event delivery": bool(event) and event in received,
        "receipt dispatch": sent.get("billing.send-invoice-receipt"),
        "Inventory dispatch": sent.get("inventory.reserve"),
        "active saga": any(row.get("correlationId") == invoice and row.get("isCompleted") is False for row in sagas),
        "timeout dispatch": event and any(row.get("incomingMessageId") == event and row.get("dispatchedUtc")
                                         and row.get("messageType") == "billing.invoice-payment-timeout"
                                         and row.get("dueTime") for row in outbox),
        "Inventory reservation": invoice in reservations,
    }
    return [key for key, ok in checks.items() if not ok]


def wait_for(process, stage, pending, seconds):
    deadline = time.monotonic() + seconds
    previous = None
    while True:
        if process.poll() is not None:
            raise SystemExit(f"AppHost exited during {stage} (exit {process.returncode}).")
        missing = pending()
        if not missing:
            print(stage, "passed", flush=True)
            return
        if missing != previous:
            print("Waiting for", ", ".join(missing), flush=True)
            previous = missing
        if time.monotonic() >= deadline:
            raise SystemExit(f"{stage} timed out waiting for " + ", ".join(missing))
        time.sleep(2)


def observe(stream, reservations):
    # Discard dashboard tokens, customer data and raw child logs.
    for line in stream:
        if line.strip() == "MINIBUS_TOPOLOGY":
            print("Emulator topology ready for schema application.", flush=True)
        match = re.fullmatch(r"MINIBUS_RESERVED (invoice-[a-f0-9]{32})", line.strip())
        if match:
            reservations.add(match[1])


def verify(process, name, ports, env, on_ready=None):
    reservations = set()
    threading.Thread(target=observe, args=(process.stdout, reservations), daemon=True).start()
    infra = {target: ports[target] for target in INFRA.values()}

    def startup():
        missing = [key for key in ("Dashboard", *FUNCTIONS) if not request(ports[key])]
        if None in records(ports):
            missing.append("schema and SQL tooling")
        if not runner["isolated_ready"](name, infra):
            missing.append("SQL, storage and emulator topology")
        if "Showcase" in ports and request(ports["Showcase"], "/ready") is None:
            missing.append("showcase SQL, broker management, DLQ and journal")
        return missing

    with report.stage("Readiness", reason="Aspire services did not become ready"):
        wait_for(process, "Aspire readiness", startup, 240)
    if "Showcase" in ports:
        print(f"Showcase http://127.0.0.1:{ports['Showcase']}", flush=True)
        print("Presenter code file:", Path(env["ShowcaseDirectory"]) / "presenter", flush=True)
        if on_ready:
            return on_ready(ports, env)
        print("Press Ctrl+C to stop.", flush=True)
        raise SystemExit(f"AppHost stopped unexpectedly ({process.wait()}).")
    with report.stage("Seed", reason="Billing seed failed"):
        seed = subprocess.run(["dotnet", str(SEED), "--seed"], capture_output=True, text=True, timeout=40,
                              env=dict(env, ServiceBus=env["Parameters__servicebus-connection-string"]))
        match = re.search(r"Seeded CreateInvoice '(invoice-[a-f0-9]{32})'.*Service Bus message '([a-f0-9-]+)'", seed.stdout)
        if seed.returncode or not match:
            raise SystemExit("Billing seed failed or did not return invoice and message identifiers.")
        print("Billing seeded once.", flush=True)
    with report.stage("Workflow", reason="Required workflow effects not confirmed"):
        wait_for(process, "Billing workflow",
                 lambda: missing_effects(records(ports), *match.groups(), reservations), 150)


def stop(process, name):
    runtime = runner["RUNTIME"]
    # Track only Aspire session networks attached to this run.
    networks = set()
    owned = {service.replace("minibus-billing", name) for service in runner["SERVICES"]}
    for container in owned:
        data = runner["probe"](runtime, "inspect", "--format", "{{json .NetworkSettings.Networks}}", container)
        if data:
            try:
                mappings = json.loads(data)
            except ValueError:
                mappings = None
            if isinstance(mappings, dict):
                networks.update(key for key in mappings if key.startswith("aspire-session-network-"))
    stop_owned(process, graceful=True)
    for attempt in range(20):
        names = runner["probe"](runtime, "ps", "-a", "--format", "{{.Names}}")
        if names is not None and not owned.intersection(names.splitlines()):
            active = runner["probe"](runtime, "network", "ls", "--format", "{{.Name}}")
            if active is not None and not networks.intersection(active.splitlines()):
                print("Stopped", name, flush=True)
                return
            # Forced Windows Job shutdown can leave the AppHost network behind.
            if sys.platform == "win32" and active and attempt >= 8:
                for network in networks.intersection(active.splitlines()):
                    runner["probe"](runtime, "network", "rm", network)
        if attempt == 8 and names is not None:
            for container in owned.intersection(names.splitlines()):
                runner["probe"](runtime, "rm", "-f", container)
        time.sleep(1)
    raise SystemExit(f"Could not verify cleanup for {name}.")


def main(showcase=False, on_ready=None):
    os.chdir(ROOT)
    with report.stage("Prerequisites", "blocked", "Check license acceptance, tools and runtime"):
        if os.environ.get("ACCEPT_EULA") != "Y":
            raise SystemExit("Aspire verification requires ACCEPT_EULA=Y for SQL Server and the Service Bus emulator.")
        runner["validate_runtime"]()
        for tool in ("dotnet", "func", runner["RUNTIME"]):
            if not shutil.which(tool):
                raise SystemExit("Missing prerequisite " + tool)
        if runner["probe"](runner["RUNTIME"], "info") is None:
            raise SystemExit("Local container runtime unavailable.")
    with report.stage("Build", reason="AppHost build failed"):
        print("Building the AppHost...", flush=True)
        build = subprocess.run(["dotnet", "build", str(APP), "-m:1"], capture_output=True, timeout=300)
        if build.returncode:
            codes = sorted(set(re.findall(rb"error ((?:CS|MSB|NU|NETSDK)[0-9]+)", build.stdout)))
            detail = ", ".join(code.decode() for code in codes) or f"exit {build.returncode}"
            raise SystemExit(f"AppHost build failed ({detail}). Run dotnet build samples/MiniBus.Samples.AppHost -m:1.")
    name = "minibus-check-" + uuid.uuid4().hex[:16]
    ports = runner["allocate_ports"]((*EXTRA, "Showcase") if showcase else EXTRA)
    env = environment(name, ports)
    # A distinct AppHost path keeps Aspire's project cleanup separate from manual launches.
    with temporary_workspace(prefix=name) as directory:
        shutil.copy(APP / "MiniBus.Samples.AppHost.csproj", directory)
        shutil.copyfile(APP / "appsettings.json", Path(directory) / "appsettings.json")
        env["MiniBusVerificationDirectory"] = directory
        if not showcase:
            return run_host(name, ports, env)
        journal = Path(tempfile.mkdtemp(prefix="minibus-recovery-"))
        env.update(ShowcaseDirectory=str(journal), Ports__Showcase=str(ports["Showcase"]))
        try:
            run_host(name, ports, env, on_ready)
        finally:
            (journal / "presenter").unlink(missing_ok=True)
            if any(journal.iterdir()):
                print("Recovery journal:", journal, flush=True)
            else:
                journal.rmdir()


def run_host(name, ports, env, on_ready=None):
    print("Starting", name, flush=True)
    with report.stage("Launch", reason="AppHost launch failed"):
        process = launch_owned(["dotnet", "run", "--project", str(APP), "--no-build", "--no-launch-profile"],
                               cwd=APP, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                               errors="replace")
    try:
        verify(process, name, ports, env, on_ready)
    finally:
        failed = sys.exc_info()[0] is not None
        previous = {sig: signal.signal(sig, signal.SIG_IGN) for sig in (signal.SIGINT, signal.SIGTERM)}
        try:
            with report.teardown():
                stop(process, name)
        except (SystemExit, OSError, subprocess.SubprocessError):
            print(f"Cleanup incomplete for {name}. Check its containers and network.", file=sys.stderr)
            if not failed:
                raise
        finally:
            for sig, handler in previous.items():
                signal.signal(sig, handler)


if __name__ == "__main__":
    def cancel(sig, frame):
        raise SystemExit(128 + sig)

    signal.signal(signal.SIGTERM, cancel)
    signal.signal(signal.SIGINT, cancel)
    try:
        if sys.argv[1:] == ["--showcase"]:
            main(showcase=True)
        elif sys.argv[1:]:
            raise SystemExit("Unexpected arguments.")
        else:
            with report.run("aspire", ["Prerequisites", "Build", "Launch", "Readiness", "Seed", "Workflow"]):
                main()
    except (OSError, subprocess.SubprocessError) as error:
        raise SystemExit(f"Aspire verification failed ({type(error).__name__}). Check the last stage above.") from None
