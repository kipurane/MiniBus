"""Smoke-test the Release packages in a disposable copy of tracked working files."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET
import zipfile

from verification_report import report
from verify_harness_consumer import verify_harness_consumer

ROOT = Path(__file__).resolve().parents[1]


def select_toolchain(root):
    node = subprocess.check_output(["node", "--version"], text=True).strip()
    if not node.startswith("v24."):
        raise SystemExit(f"Release checks require Node.js 24. Found {node}.")

    # Limit roll-forward only in the temporary checkout, including template commands.
    config = root / "global.json"
    settings = json.loads(config.read_text())
    settings["sdk"].update(rollForward="latestFeature", allowPrerelease=False)
    config.write_text(json.dumps(settings))
    sdk = subprocess.check_output(["dotnet", "--version"], cwd=root, text=True).strip()
    if not sdk.startswith("10."):
        raise SystemExit(f"Release checks require .NET SDK 10. Found {sdk}.")
    print(f"Release toolchain: .NET SDK {sdk}, Node.js {node}", flush=True)


def verify_assets(web, package, marker):
    files = {"staticwebassets/" + p.relative_to(web / "wwwroot").as_posix(): p.read_bytes()
             for p in (web / "wwwroot").rglob("*") if p.is_file()}
    required = {"staticwebassets/index.html", "staticwebassets/assets/index.js", "staticwebassets/assets/index.css"}
    if not required <= files.keys() or marker.encode() not in files["staticwebassets/index.html"]:
        raise RuntimeError("Vite did not produce the expected frontend")
    with zipfile.ZipFile(package) as archive:
        names = [name for name in archive.namelist() if name.startswith("staticwebassets/")]
        if sorted(names) != sorted(files):
            raise RuntimeError(f"Unexpected web package contents: {names}")
        for name in names:
            if archive.read(name) != files[name]:
                raise RuntimeError(f"Stale packaged asset: {name}")


def check_invalid_archives(web, package, marker):
    with zipfile.ZipFile(package) as archive:
        assets = {name: archive.read(name) for name in archive.namelist()
                  if name.startswith("staticwebassets/")}
    invalid = web.parent.parent / "invalid.nupkg"
    for case in ("missing", "extra", "stale"):
        files = assets.copy()
        if case == "missing":
            del files["staticwebassets/assets/index.js"]
        elif case == "extra":
            files["staticwebassets/obsolete.js"] = b"obsolete"
        else:
            files["staticwebassets/index.html"] = b"old"
        with zipfile.ZipFile(invalid, "w") as archive:
            for name, content in files.items():
                archive.writestr(name, content)
        try:
            verify_assets(web, invalid, marker)
        except RuntimeError as error:
            expected = "Stale packaged asset" if case == "stale" else "Unexpected web package contents"
            if not str(error).startswith(expected):
                raise
        else:
            raise RuntimeError(f"Accepted {case} web assets")
    print("Rejected missing, extra and stale packaged assets", flush=True)


def check_invalid_manifest(root, web):
    manifest = web / "ClientApp/package.json"
    lock = web / "ClientApp/package-lock.json"
    before = lock.read_bytes()
    data = json.loads(manifest.read_text())
    locked = json.loads(before)["packages"]["node_modules/react"]["version"]
    data["dependencies"]["react"] = "18.3.1" if locked != "18.3.1" else "19.0.0"
    manifest.write_text(json.dumps(data))
    result = subprocess.run(["dotnet", "pack", web, "-c", "Release", "--no-restore"],
                            cwd=root, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    if lock.read_bytes() != before:
        raise RuntimeError("Failed pack rewrote package-lock.json")
    if result.returncode == 0 or "npm ci" not in result.stdout or "lock file's react@" not in result.stdout:
        raise RuntimeError(f"Expected npm ci to reject the React mismatch.\n{result.stdout[-3000:]}")
    print("Rejected inconsistent React dependency without changing the lockfile", flush=True)


def verify_release(root):
    with report.stage("Toolchain", "blocked", "Requires .NET 10 and Node.js 24"):
        select_toolchain(root)
    web = root / "src/MiniBus.Tooling.Web"
    client = web / "ClientApp"
    index = client / "index.html"
    original = index.read_text()
    lock = client / "package-lock.json"
    stale = client / "node_modules/.stale"
    packages = root / "artifacts/packages"
    version = ET.parse(root / "Directory.Build.props").findtext(".//PackageVersion")

    expected = {f"{project.stem}.{version}.nupkg" for project in (root / "src").glob("*/*.csproj")}

    for phase in ("clean", "incremental"):
        with report.stage(phase, reason="Release pack or consumer check failed"):
            marker = f"MiniBus {phase} verification"
            index.write_text(original.replace("</title>", marker + "</title>"))
            if phase == "incremental":
                stale.touch()
                # Change the lockfile without changing the resolved dependency graph.
                lock.write_bytes(lock.read_bytes() + b"\n")
            expected_lock = lock.read_bytes()
            start = time.monotonic()
            subprocess.run(["dotnet", "pack", "MiniBus.sln", "-c", "Release"], cwd=root, check=True)
            print(f"{phase} Release pack: {time.monotonic() - start:.2f}s", flush=True)
            if stale.exists() or lock.read_bytes() != expected_lock:
                raise RuntimeError("Expected a clean install with an unchanged lockfile")
            actual = {p.name for p in packages.glob("*.nupkg")}
            if actual != expected:
                raise RuntimeError(f"Package set differs by {sorted(expected ^ actual)}")
            package = packages / f"MiniBus.Tooling.Web.{version}.nupkg"
            verify_assets(web, package, marker)

            if phase == "clean":
                check_invalid_archives(web, package, marker)
                verify_consumers(root, packages, version)

    with report.stage("Publish", reason="Publish or lockfile check failed"):
        marker = "MiniBus publish verification"
        index.write_text(original.replace("</title>", marker + "</title>"))
        stale.touch()
        output = root / "published"
        subprocess.run(["dotnet", "publish", web, "-c", "Release", "-o", output], cwd=root, check=True)
        if stale.exists() or marker not in (output / "wwwroot/index.html").read_text():
            raise RuntimeError("Publish reused stale dependencies or HTML")
        check_invalid_manifest(root, web)


def verify_consumers(root, packages, version):
    tools = root / "tools"
    env = dict(os.environ, NUGET_PACKAGES=str(root / "consumer-packages"),
               DOTNET_CLI_HOME=str(root / "cli-home"))
    subprocess.run(["dotnet", "tool", "install", "MiniBus.Tooling.Cli", "--version", version,
                    "--tool-path", tools, "--source", packages], cwd=root, env=env, check=True)
    cli = tools / ("minibus.exe" if os.name == "nt" else "minibus")
    help_text = subprocess.check_output([cli, "--help"], cwd=root, env=env, text=True)
    if "MiniBus local tooling" not in help_text:
        raise RuntimeError("Installed CLI did not display help")
    subprocess.run([sys.executable, "eng/verify_templates.py", "--no-pack"], cwd=root, env=env, check=True)
    worker = root / "eng/mixed-worker"
    (worker / "Consumer.csproj").write_text(
        (worker / "Consumer.csproj.in").read_text().replace("VERSION", version))
    subprocess.run(["dotnet", "restore", "--source", packages, "--source", "https://api.nuget.org/v3/index.json"],
                   cwd=worker, env=env, check=True)
    subprocess.run(["dotnet", "build", "--no-restore", "-c", "Release"], cwd=worker, env=env, check=True)
    subprocess.run(["dotnet", "bin/Release/net10.0/Consumer.dll"], cwd=worker, env=env, check=True)
    # A same-version package from a public feed must never mask a broken local build.
    for name in ("MiniBus.Core", "MiniBus.AzureFunctions", "MiniBus.AzureServiceBus", "MiniBus.Analyzers",
                 "MiniBus.AzureFunctions.SourceGenerators"):
        filename = f"{name}.{version}.nupkg"
        restored = Path(env["NUGET_PACKAGES"]) / name.lower() / version / filename.lower()
        if restored.read_bytes() != (packages / filename).read_bytes():
            raise RuntimeError(f"Generated app did not restore the local {filename}")

    verify_harness_consumer(root, packages, version, env)


if __name__ == "__main__":
    with report.run("release", ["Copy", "Toolchain", "clean", "incremental", "Publish"]):
        workspace = tempfile.TemporaryDirectory(prefix="minibus-release-")
        try:
            with report.stage("Copy", reason="Could not copy tracked files"):
                directory = workspace.name
                root = Path(directory).resolve()
                paths = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT)
                for path in paths.split(b"\0")[:-1]:
                    relative = os.fsdecode(path)
                    if (ROOT / relative).is_symlink():
                        continue
                    (root / relative).parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(ROOT / relative, root / relative)
            verify_release(root)
        finally:
            failed = sys.exc_info()[0] is not None
            try:
                with report.teardown():
                    workspace.cleanup()
            except OSError:
                print("Release workspace cleanup failed.", file=sys.stderr)
                if not failed:
                    raise
