"""Pack once, then verify the installed SQL schema with both consumer SDKs."""

import json
import subprocess
import tempfile
from pathlib import Path
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
SQL = "MiniBus.Persistence.Sql"


def dotnet(directory, *args):
    subprocess.run(["dotnet", *args], cwd=directory, check=True)


def verify_consumer(directory, major, version, scripts):
    directory.mkdir()
    (directory / "global.json").write_text(json.dumps({
        "sdk": {"version": f"{major}.0.100", "rollForward": "latestFeature"}
    }))
    (directory / "Consumer.csproj").write_text(f"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="{SQL}" Version="[{version}]" />
  </ItemGroup>
</Project>
""")
    dotnet(directory, "--version")
    dotnet(directory, "restore", "--packages", "packages", "--configfile", "../NuGet.Config")
    assets = json.loads((directory / "obj/project.assets.json").read_text())
    content = assets["targets"]["net10.0"][f"{SQL}/{version}"]["contentFiles"]
    actions = {path: item["buildAction"] for path, item in content.items() if path.endswith(".sql")}
    if actions != dict.fromkeys(scripts, "None"):
        raise SystemExit(f"Unexpected restored schema assets: {actions}")
    print(f"Verified {len(actions)} scripts with build action None", flush=True)
    dotnet(directory, "build", "-c", "Release", "--no-restore")


with tempfile.TemporaryDirectory(prefix="minibus-sql-") as temp:
    work = Path(temp)
    feed = work / "feed"
    for project in ("MiniBus.Core", SQL):
        dotnet(ROOT, "pack", f"src/{project}/{project}.csproj", "-c", "Release", "-o", feed)

    package, = feed.glob(f"{SQL}.*.nupkg")
    version = package.name[len(SQL) + 1:-len(".nupkg")]
    scripts = {f"contentFiles/any/any/Schema/{p.name}": p.read_bytes()
               for p in (ROOT / "src" / SQL / "Schema").glob("*.sql")}
    with ZipFile(package) as archive:
        paths = sorted(name for name in archive.namelist() if name.endswith(".sql"))
        if not scripts or paths != sorted(scripts):
            raise SystemExit(f"Unexpected schema paths: {paths}")
        for path, data in scripts.items():
            if archive.read(path) != data:
                raise SystemExit(f"Packaged script differs from source: {path}")

    # Only the freshly built feed may supply MiniBus packages.
    (work / "NuGet.Config").write_text("""
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="feed" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="MiniBus.*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""")
    for major in (10, 11):
        verify_consumer(work / f"sdk{major}", major, version, scripts)
