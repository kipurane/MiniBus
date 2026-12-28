"""Audit the solution on the native SDK platform or the locked tooling client."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

from verification_report import report as evidence

ROOT = Path(__file__).resolve().parents[1]
CLIENT = ROOT / "src/MiniBus.Tooling.Web/ClientApp"
ASSETS = ROOT / "samples/MiniBus.Samples.AppHost/obj/project.assets.json"


def audit_nuget(rid):
    # NuGet prints the package, resolved version, severity and advisory URL.
    subprocess.run([
        "dotnet", "restore", "MiniBus.sln", "--force-evaluate",
        "-p:NuGetAudit=true", "-p:NuGetAuditMode=all", "-p:NuGetAuditLevel=low",
        "-warnaserror:NU1900,NU1903,NU1904,NU1905",
    ], cwd=ROOT, check=True)
    prefix = "Aspire.Dashboard.Sdk." + (rid + "/" if rid else "")
    dashboards = [key for key in json.loads(ASSETS.read_text())["libraries"]
                  if key.startswith(prefix)]
    if not dashboards:
        raise ValueError(f"Missing restored {prefix} in {ASSETS}")
    print("Audited", *dashboards)


def advisory_urls(findings, name, seen):
    if name in seen:
        return set()
    seen.add(name)
    urls = set()
    for cause in findings[name]["via"]:
        if isinstance(cause, str):
            urls.update(advisory_urls(findings, cause, seen))
        else:
            urls.add(cause["url"])
    return urls


def report_npm(report, packages):
    findings = report["vulnerabilities"]
    counts = report["metadata"]["vulnerabilities"]
    if report["auditReportVersion"] != 2 or counts["total"] != len(findings):
        raise ValueError("Unexpected npm audit report")
    failed = counts["high"] or counts["critical"]
    for name, finding in findings.items():
        severity = finding["severity"]
        versions = sorted({packages[path]["version"] for path in finding["nodes"]})
        urls = sorted(advisory_urls(findings, name, set()))
        if not versions or not urls or severity not in ("info", "low", "moderate", "high", "critical"):
            raise ValueError(f"Incomplete npm finding for {name}")
        print(f"{severity} {name} {', '.join(versions)}", *urls)
        failed = failed or severity in ("high", "critical")
    print(f"npm audit reported {len(findings)} affected packages")
    return bool(failed)


def audit_npm():
    result = subprocess.run([
        "npm.cmd" if sys.platform == "win32" else "npm", "audit", "--package-lock-only", "--include=dev", "--include=optional",
        "--audit-level=high", "--json",
    ], cwd=CLIENT, stdout=subprocess.PIPE, text=True)
    report = json.loads(result.stdout)
    if "error" in report:
        raise ValueError("npm audit failed to retrieve advisories")
    packages = json.loads((CLIENT / "package-lock.json").read_text())["packages"]
    return report_npm(report, packages) or result.returncode != 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("ecosystem", choices=["nuget", "npm"])
    parser.add_argument("--expected-rid", help="Require a specific Aspire Dashboard RID")
    args = parser.parse_args()
    try:
        with evidence.run("audit"), evidence.stage(args.ecosystem, reason="Audit failed or found blocking advisories"):
            if args.ecosystem == "nuget":
                audit_nuget(args.expected_rid)
            elif audit_npm():
                sys.exit(1)
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        sys.exit(f"Dependency audit failed: {error}")
