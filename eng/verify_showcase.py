"""Run the presenter workflow, check teardown and launch a second clean session."""
import http.client
import json
import os
import signal
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import verify_aspire

ROOT = Path(__file__).resolve().parents[1]


def walkthrough(origin, presenter, fresh):
    env = dict(os.environ, SHOWCASE_FRESH_ONLY="1" if fresh else "")
    subprocess.run(["node", "eng/showcase-browser.cjs", origin, presenter,
                    env.get("SHOWCASE_SCREENSHOTS", "")], env=env, cwd=ROOT, check=True, timeout=300)


def check_restart(ports, env, stages):
    # Each stage starts a new presenter against the same isolated SQL database.
    project = ROOT / "samples/MiniBus.Samples.Showcase"
    port = verify_aspire.runner["allocate_ports"](["Probe"])["Probe"]
    origin = f"http://127.0.0.1:{port}"
    with tempfile.TemporaryDirectory() as directory:
        settings = dict(env, ShowcaseDirectory=directory, ShowcaseSql=env["Parameters__billing-sql"],
                        ShowcasePort=str(port), ToolingPort=str(ports["Tooling"]), AmqpPort=str(ports[5672]),
                        ManagementPort=str(ports[5300]))
        recovery_id = "recover-" + "A" * 64  # ProbeStatus.Id in ShowcaseSmoke
        journal = Path(directory) / f"{recovery_id}.jsonl"
        preview = dict(Namespace="localhost", Entity="inventory-queue", Topic=None, SequenceNumber=42,
                       EnqueuedAt="1970-01-01T00:00:00Z", Destination="inventory-queue",
                       RecoveryId=recovery_id, ExpiresAt="2026-01-01T00:05:00Z")
        for stage in stages:
            if stage not in ("Queued", "Missing"):
                with journal.open("a") as stream:
                    print(json.dumps(dict(Stage=stage, Preview=preview, Actor="presenter", Reason="test",
                                          At="2026-01-01T00:00:00Z")), file=stream)
            process = subprocess.Popen(["dotnet", "bin/Debug/net10.0/MiniBus.Samples.Showcase.dll"],
                                       cwd=project, env=settings, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            connection = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
            try:
                verify_aspire.wait_for(process, "Showcase restart",
                                       lambda: [] if verify_aspire.request(port, "/ready") == [] else ["host"], 60)
                code = (Path(directory) / "presenter").read_text()
                connection.request("POST", "/api/login", json.dumps({"code": code}),
                                   {"Content-Type": "application/json", "Origin": origin})
                login = connection.getresponse()
                login.read()
                if login.status != 200:
                    raise SystemExit("Presenter login failed after restart.")
                cookie = login.getheader("Set-Cookie").split(";")[0]
                connection.request("GET", "/api/orders", headers={"Cookie": cookie})
                order = json.loads(connection.getresponse().read())["orders"][0]
                if stage == "Queued":
                    if order["submission"] != "Queued" or order["received"] or order["done"]:
                        raise SystemExit("Restarted presenter lost pending submission evidence.")
                elif (order["sent"] != (stage in ("Sent", "CompletionUnknown", "Completed"))
                      or order["settled"] != (stage == "Completed") or order["done"] != order["settled"]
                      or order["reservations"] != 1):
                    raise SystemExit("Restarted presenter reported an incorrect recovery outcome.")
            finally:
                connection.close()
                process.terminate()
                try:
                    process.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
                    raise


def fresh_session(ports, env):
    walkthrough(f"http://127.0.0.1:{ports['Showcase']}", str(Path(env["ShowcaseDirectory"]) / "presenter"), True)

    def smoke(phase):
        subprocess.run(["dotnet", "run", "--project", "eng/ShowcaseSmoke", "--", phase],
                       cwd=ROOT, check=True, timeout=120,
                       env=dict(os.environ, ShowcaseSql=env["Parameters__billing-sql"]))

    smoke("--hold")
    check_restart(ports, env, ["Queued"])
    smoke("--resume")
    check_restart(ports, env, ["Missing", "SendUnknown", "Sent", "CompletionUnknown", "Completed"])


def session(cancel_during_startup=False):
    with tempfile.TemporaryDirectory() as work:
        log = Path(work) / "session.log"
        with log.open("w") as stream:
            host = subprocess.Popen(["./eng/showcase.sh"], cwd=ROOT, stdout=stream, stderr=subprocess.STDOUT,
                                    start_new_session=True)
        try:
            deadline = time.monotonic() + 600
            while host.poll() is None and time.monotonic() < deadline:
                lines = log.read_text().splitlines()
                if cancel_during_startup and any(line.startswith("Waiting for") for line in lines):
                    return
                if "Press Ctrl+C to stop." in lines:
                    origin = next(line.split()[1] for line in lines if line.startswith("Showcase http"))
                    presenter = next(line.split(": ", 1)[1] for line in lines if line.startswith("Presenter code file:"))
                    walkthrough(origin, presenter, False)
                    return
                time.sleep(1)
            raise SystemExit("Showcase did not become ready.")
        finally:
            failed = sys.exc_info()[0] is not None
            if host.poll() is None:
                host.terminate()
            host.wait(timeout=150)
            output = log.read_text()
            print(output, flush=True)
            if "Stopped minibus-check-" not in output and not failed:
                raise SystemExit("Showcase cleanup not confirmed.")


if __name__ == "__main__":
    def cancel(sig, frame):
        raise SystemExit(128 + sig)

    signal.signal(signal.SIGTERM, cancel)
    session()
    verify_aspire.main(showcase=True, on_ready=fresh_session)
    session(cancel_during_startup=True)
