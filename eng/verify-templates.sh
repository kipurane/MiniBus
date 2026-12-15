#!/usr/bin/env bash

set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
package_output="$repo_root/artifacts/packages"
template_package="$package_output/MiniBus.Templates.0.1.0-preview.1.nupkg"
work_root="$(mktemp -d "${TMPDIR:-/tmp}/minibus-template-verify.XXXXXX")"

cleanup() {
  rm -rf "$work_root"
}

trap cleanup EXIT

export DOTNET_CLI_HOME="$work_root/dotnet-home"
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

mkdir -p "$DOTNET_CLI_HOME" "$package_output"

if [[ "${1:-}" != "--no-pack" ]]; then
  for project in MiniBus.Core MiniBus.AzureServiceBus MiniBus.AzureFunctions MiniBus.Analyzers MiniBus.Templates; do
    dotnet pack "$repo_root/src/$project/$project.csproj" -c Release -o "$package_output"
  done
fi

dotnet new install "$template_package" --force
dotnet new minibus-functionapp -n TemplateVerificationApp -o "$work_root/generated"
grep -Fxq 'local.settings.json' "$work_root/generated/.gitignore"
python3 "$repo_root/eng/verify-template-checklist.py" "$work_root/generated"
dotnet build "$work_root/generated/TemplateVerificationApp.csproj" \
  -c Release \
  --source "$package_output" \
  --source https://api.nuget.org/v3/index.json
