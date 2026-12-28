"""Run the delivery matrix on the integration runner's disposable stack."""
import os
import runpy
from pathlib import Path


def main():
    os.chdir(Path(__file__).resolve().parents[1])
    runner = runpy.run_path("eng/run-integration.py")
    runner["validate_runtime"]()
    runner["configure_local"]()
    project = "eng/DeliveryBenchmark"
    runner["run_command"](["dotnet", "build", project, "-c", "Release"], os.environ, timeout=300)
    with runner["isolated_stack"]() as env:
        runner["run_command"](
            ["dotnet", "run", "--no-build", "-c", "Release", "--project", project], env, timeout=600)


if __name__ == "__main__":
    main()
