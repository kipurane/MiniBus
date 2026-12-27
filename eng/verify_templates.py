"""Install the local template and build a generated app in a clean CLI home."""

import argparse
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


def verify(root, work, pack):
    packages = root / "artifacts/packages"
    packages.mkdir(parents=True, exist_ok=True)
    version = ET.parse(root / "Directory.Build.props").findtext(".//PackageVersion")
    home = work / "dotnet-home"
    home.mkdir()
    env = dict(os.environ, DOTNET_CLI_HOME=str(home), DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1")

    def run(*command):
        subprocess.run(command, cwd=root, env=env, check=True)

    if pack:
        for name in ("Core", "AzureServiceBus", "AzureFunctions", "Analyzers", "Templates"):
            project = f"MiniBus.{name}"
            run("dotnet", "pack", root / "src" / project / f"{project}.csproj", "-c", "Release", "-o", packages)
    generated = work / "generated"
    run("dotnet", "new", "install", packages / f"MiniBus.Templates.{version}.nupkg", "--force")
    run("dotnet", "new", "minibus-functionapp", "-n", "TemplateVerificationApp", "-o", generated)
    if "local.settings.json" not in (generated / ".gitignore").read_text(encoding="utf-8").splitlines():
        raise SystemExit("Generated app must ignore local.settings.json")
    run(sys.executable, root / "eng/verify-template-checklist.py", generated)
    run("dotnet", "build", generated / "TemplateVerificationApp.csproj", "-c", "Release",
        "--source", packages, "--source", "https://api.nuget.org/v3/index.json")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--no-pack", action="store_true")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="minibus-template-") as directory:
        verify(ROOT, Path(directory), not args.no_pack)
