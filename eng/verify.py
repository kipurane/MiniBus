"""Run MiniBus verification locally or in CI. Live Azure tests run separately."""

import argparse
import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

from verification_process import contain_windows_tree
from verification_report import Report, RunSummary, elapsed

ROOT = Path(__file__).resolve().parents[1]
CLIENT = ROOT / "src/MiniBus.Tooling.Web/ClientApp"
PYTHON = sys.executable
NPM = "npm.cmd" if sys.platform == "win32" else "npm"
STAGES = ("preflight", "quick", "integration", "aspire", "release", "audit")
REPORT = "MINIBUS_VERIFICATION_REPORT"


def parse_args(argv):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    modes = parser.add_subparsers(dest="mode", required=True)
    modes.add_parser("preflight", help="Report local prerequisites")
    quick = modes.add_parser("quick", help="Build and test without local services")
    quick.add_argument("part", nargs="?", choices=("solution", "dotnet", "client"))
    quick.add_argument("--check-emulator-skips", action="store_true", help="Requires an offline broker")
    sql = modes.add_parser("sql", help="Run SQL fixtures on a disposable SQL Server")
    sql.add_argument("--filter", help="Literal substring of a fully qualified SQL test name")
    integration = modes.add_parser("integration", help="Require SQL, Azurite and emulator tests")
    integration.add_argument("--isolated", action="store_true")
    integration.add_argument("--verify-desktop", action="store_true", help="Check Docker Desktop isolation alongside shared Billing")
    integration.add_argument("--solution", action="store_true")
    modes.add_parser("aspire", help="Verify the isolated reference workflow")
    modes.add_parser("browser", help="Check packaged Tooling Web with Chrome and the running Billing emulator")
    modes.add_parser("release", help="Verify Release packages and consumers")
    audit = modes.add_parser("audit", help="Audit dependencies")
    audit.add_argument("ecosystem", nargs="?", choices=("nuget", "npm"))
    audit.add_argument("--expected-rid")
    modes.add_parser("full", help="Run all stages serially with isolated integration")
    parser.set_defaults(part=None, check_emulator_skips=False, isolated=False, solution=False,
                        ecosystem=None, expected_rid=None)
    args = parser.parse_args(argv)
    if args.mode == "quick" and args.part in ("client", "dotnet") and args.check_emulator_skips:
        parser.error("--check-emulator-skips requires solution checks")
    if args.mode == "integration" and args.verify_desktop and not args.isolated:
        parser.error("--verify-desktop requires --isolated")
    if args.mode == "audit" and args.ecosystem == "npm" and args.expected_rid:
        parser.error("--expected-rid requires NuGet checks")
    return args


def offline_tests(run, evidence, selection):
    command = ["dotnet", "test", "MiniBus.sln", "--no-build", "-m:1", "--filter", selection]
    options = ["--", "RunConfiguration.TreatNoTestsAsError=true"]
    if not evidence.path:
        run("Offline tests", *command, *options)
        return
    evidence.record("LiveAzureServiceBus", "excluded", "Disabled by local runner")
    evidence.record("Infrastructure fixtures", "excluded", "SQL Server, Azurite and emulator run in integration")
    with tempfile.TemporaryDirectory() as directory:
        start = time.monotonic()
        try:
            run("Offline tests", *command, "--logger", "trx", "--results-directory", directory, *options)
        finally:
            error = sys.exc_info()[1]
            counts = dict(passed=0, failed=0, skipped=0)
            invalid = False
            for path in Path(directory).glob("*.trx"):
                try:
                    for row in ET.parse(path).findall(".//{*}UnitTestResult"):
                        key = {"Passed": "passed", "NotExecuted": "skipped"}.get(row.get("outcome"), "failed")
                        counts[key] += 1
                except (OSError, ET.ParseError, LookupError):
                    invalid = True
            failed = invalid or not sum(counts.values()) or counts["failed"]
            evidence.record("Offline results", "failed" if failed else "passed",
                            "Failed or incomplete test results" if failed else None, elapsed(start), counts)
            if failed and error is None:
                raise SystemExit("Failed or incomplete offline test results")


def quick_checks(env, part=None, check_emulator_skips=False, target=None):
    evidence = Report()

    def run(label, *command, cwd=ROOT, capture=False):
        with evidence.stage(label):
            return subprocess.run(command, cwd=cwd, env=env, check=True, text=True,
                                  stdout=subprocess.PIPE if capture else None).stdout

    with evidence.run("quick", target=target or ""):
        if part != "client":
            run("Restore", "dotnet", "restore", "MiniBus.sln")
            run("Build", "dotnet", "build", "MiniBus.sln", "--no-restore")
            if part != "dotnet":
                for suite in ("integration_runner", "verify_aspire", "verification_report", "verify"):
                    run(suite, PYTHON, f"eng/test_{suite}.py")
                run("Azure stack", PYTHON, "infra/test_stack.py")
                if check_emulator_skips:
                    run("Emulator skips", PYTHON, "eng/test_emulator_skips.py")
            selection = run("Selection", PYTHON, "eng/run-integration.py", "--offline-filter", capture=True).strip()
            if not selection:
                raise SystemExit("Missing offline test filter")
            offline_tests(run, evidence, selection)
        if part in (None, "client"):
            run("Install client", NPM, "ci", cwd=CLIENT)
            run("Test client", NPM, "test", cwd=CLIENT)
            run("Build client", NPM, "run", "build", cwd=CLIENT)


def run_stage(command, env, *, log=None):
    # Wait for the runner's cleanup even when only the wrapper receives SIGTERM.
    with subprocess.Popen(command, cwd=ROOT, env=env, stdout=log,
                          stderr=subprocess.STDOUT if log is not None else None) as child:
        terminated = False

        def terminate(*_):
            nonlocal terminated
            if not terminated:
                terminated = True
                child.terminate()

        previous = signal.signal(signal.SIGTERM, terminate)
        try:
            try:
                status = child.wait()
            except KeyboardInterrupt:
                child.wait()
                raise
        finally:
            signal.signal(signal.SIGTERM, previous)
        if terminated:
            raise SystemExit(143)
        if status:
            raise SystemExit(status if status > 0 else 128 - status)


def main(argv=None):
    args = parse_args(argv)
    env = dict(os.environ, MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS="false")
    env.pop("MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING", None)
    report = env.pop(REPORT, None)
    full = args.mode == "full"

    modes = STAGES if full else (args.mode,)
    names = [name for name in modes if name != "audit"]
    if "audit" in modes:
        names.extend([args.ecosystem] if args.ecosystem else ["nuget", "npm"])
    summary = RunSummary(report, args.mode, names)

    def stage(name, *command):
        settings = env.copy()
        with summary.stage(name) as path:
            if path:
                settings[REPORT] = str(path)
            run_stage(command, settings)

    for mode in modes:
        print(f"==> {mode}", flush=True)
        if mode == "preflight":
            stage(mode, PYTHON, "eng/run-integration.py", "--preflight")
        elif mode == "quick":
            with summary.stage(mode) as path:
                quick_checks(env, args.part, args.check_emulator_skips, path)
        elif mode == "sql":
            flags = [] if args.filter is None else ["--filter", args.filter]
            stage(mode, PYTHON, "eng/run-integration.py", "--sql", *flags)
        elif mode == "integration":
            flags = ["--isolated"] if full or args.isolated else []
            if not full and args.verify_desktop:
                flags.append("--verify-desktop")
            if args.solution:
                flags.append("--solution")
            stage(mode, PYTHON, "eng/run-integration.py", *flags)
        elif mode == "aspire":
            stage(mode, PYTHON, "eng/verify_aspire.py")
        elif mode == "browser":
            from verify_browser import verify_browser
            with summary.stage(mode) as path:
                verify_browser(ROOT, lambda command: run_stage(command, env), path)
        elif mode == "release":
            stage(mode, PYTHON, "eng/verify-release.py")
        elif mode == "audit":
            if args.ecosystem != "npm":
                rid = [] if not args.expected_rid else ["--expected-rid", args.expected_rid]
                stage("nuget", PYTHON, "eng/audit_dependencies.py", "nuget", *rid)
            if args.ecosystem != "nuget":
                stage("npm", PYTHON, "eng/audit_dependencies.py", "npm")


if __name__ == "__main__":
    def terminate(*_):
        raise SystemExit(143)

    signal.signal(signal.SIGTERM, terminate)
    try:
        contain_windows_tree()
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
    except OSError as error:
        sys.exit(f"Verification failed: {error}")
    except KeyboardInterrupt:
        sys.exit(130)
