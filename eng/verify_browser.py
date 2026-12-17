"""Exercise the Web package against the running loopback Service Bus emulator."""

from pathlib import Path
import shutil
import socket
import tempfile
import zipfile

from verification_report import Report


def prepare_host(web, packages, host):
    # Use build output only for runtime configuration and dependencies.
    name = "MiniBus.Tooling.Web"
    package, = packages.glob(f"{name}.*.nupkg")
    shutil.copytree(web / "bin/Release/net10.0", host,
                    ignore=shutil.ignore_patterns("wwwroot", "ClientApp", "appsettings*.json",
                                                  f"{name}.dll", "*.staticwebassets.*"))
    with zipfile.ZipFile(package) as archive:
        (host / f"{name}.dll").write_bytes(archive.read(f"lib/net10.0/{name}.dll"))
        for asset in ("index.html", "assets/index.js", "assets/index.css"):
            target = host / "wwwroot" / asset
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(archive.read("staticwebassets/" + asset))


def verify_browser(root, run, target):
    evidence = Report()
    web = root / "src/MiniBus.Tooling.Web"
    harness = root / "eng/BrowserSmoke"
    with evidence.run("browser", ["Emulator", "Pack", "Browser"], target=target or ""):
        with evidence.stage("Emulator", "blocked", "Start the Billing emulator on ports 5672 and 5300"):
            for port in (5672, 5300):
                try:
                    with socket.create_connection(("127.0.0.1", port), timeout=3):
                        pass
                except OSError:
                    raise SystemExit(f"Start the Billing emulator. Loopback port {port} is unavailable.") from None
        workspace = tempfile.TemporaryDirectory(prefix="minibus-browser-")
        try:
            packages = Path(workspace.name).resolve()
            host = packages / "host"
            with evidence.stage("Pack"):
                run(("dotnet", "pack", str(web), "-c", "Release", "-o", str(packages)))
                prepare_host(web, packages, host)
                run(("dotnet", "build", str(harness), "-c", "Release"))
            with evidence.stage("Browser", reason="Check Chrome, the emulator and the packed Web app"):
                run(("dotnet", str(harness / "bin/Release/net10.0/BrowserSmoke.dll"), str(host)))
        finally:
            with evidence.teardown():
                workspace.cleanup()
