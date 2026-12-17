"""Run the example distributed in the processor harness NuGet package."""

import json
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET
import zipfile

HARNESS = "MiniBus.AzureFunctions.Testing"
EXAMPLE = "DeliveryTests.DuplicateCompletesTwiceAndPublishesOnce"


def read_example(package):
    with zipfile.ZipFile(package) as archive:
        readme = archive.read("README.md").decode("utf-8-sig").replace("\r\n", "\n")
    sections = re.split(r"^## ", readme, flags=re.MULTILINE)
    section = next((s for s in sections if s.startswith("Redeliver a committed message\n")), "")
    examples = re.findall(r"^```csharp\n(.*?)^```$", section, re.MULTILINE | re.DOTALL)
    if len(examples) != 1:
        raise RuntimeError(f"Expected one redelivery example in {HARNESS} README.md")
    return examples[0]


def check_restore(consumer, packages, version, cache):
    assets = json.loads((consumer / "obj/project.assets.json").read_text(encoding="utf-8"))
    for name in (HARNESS, "MiniBus.AzureFunctions", "MiniBus.AzureServiceBus", "MiniBus.Core"):
        library = assets["libraries"].get(f"{name}/{version}")
        if not library or library["type"] != "package":
            raise RuntimeError(f"Harness consumer did not reference {name} {version}")
        filename = f"{name}.{version}.nupkg"
        restored = cache / library["path"] / filename.lower()
        if restored.read_bytes() != (packages / filename).read_bytes():
            raise RuntimeError(f"Harness consumer did not restore the local {filename}")


def check_result(trx):
    rows = ET.parse(trx).findall(".//{*}UnitTestResult")
    results = [(row.get("testName"), row.get("outcome")) for row in rows]
    if results != [(EXAMPLE, "Passed")]:
        raise RuntimeError(f"Expected {EXAMPLE} to pass once, got {results}")


def verify_harness_consumer(root, packages, version, env):
    consumer = root / "harness-consumer"
    consumer.mkdir()
    example = read_example(packages / f"{HARNESS}.{version}.nupkg")
    (consumer / "DeliveryTests.cs").write_text(example, encoding="utf-8")
    (consumer / "Consumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <IsTestProject>true</IsTestProject>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="{HARNESS}" Version="[{version}]" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    subprocess.run(["dotnet", "restore", "--source", packages, "--source", "https://api.nuget.org/v3/index.json"],
                   cwd=consumer, env=env, check=True)
    check_restore(consumer, packages, version, Path(env["NUGET_PACKAGES"]))
    subprocess.run(["dotnet", "test", "--no-restore", "-c", "Release", "--results-directory", consumer,
                    "--logger", "trx;LogFileName=example.trx", "--", "RunConfiguration.TreatNoTestsAsError=true"],
                   cwd=consumer, env=env, check=True)
    check_result(consumer / "example.trx")
    print(f"Verified packaged {HARNESS} README example and local dependencies", flush=True)
