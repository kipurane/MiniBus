"""Run the delivery matrix on the integration runner's disposable stack."""
import argparse
import os
import runpy
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--correctness", action="store_true", help="Run cross-process recovery checks instead of timing delivery")
    args = parser.parse_args()
    os.chdir(Path(__file__).resolve().parents[1])
    runner = runpy.run_path("eng/run-integration.py")
    runner["validate_runtime"]()
    runner["configure_local"]()
    project = "eng/DeliveryBenchmark"
    runner["run_command"](["dotnet", "build", project, "-c", "Release"], os.environ, timeout=300)
    with runner["isolated_stack"]() as env:
        command = ["dotnet", "run", "--no-build", "-c", "Release", "--project", project]
        if args.correctness:
            command.extend(["--", "--correctness"])
        runner["run_command"](command, env, timeout=600)


if __name__ == "__main__":
    main()
