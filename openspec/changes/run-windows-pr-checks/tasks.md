# Tasks

## 1. Windows verification

- [x] 1.1 Test the portable .NET selection, failure handling and existing solution checks.
- [x] 1.2 Add the independent Windows job and verify its documented command locally.
- [ ] 1.3 Record a passing Windows pull request run with URL and revision.

## Verification

- **1.1** On macOS, `python3 eng/test_verify.py` passed 18 tests. In VerificationTests, `test_dotnet_only_runs_serial_offline_solution` checks the exact commands and live settings, `test_dotnet_stops_at_failed_command_or_empty_selection` checks each failure boundary and `test_rejects_conflicting_options_before_execution` rejects the Ubuntu-only skip check. `python3 eng/verify.py quick solution` passed 61 Python and 736 .NET tests.
- **1.2** Parsed `.github/workflows/verify.yml` with Ruby YAML and inspected the four independent jobs. The README PowerShell command run locally with `python3 eng/verify.py quick dotnet` passed the same 736 tests across 16 assemblies. Both local runs had zero failures and skips. The shared filter excluded five service fixtures and live Azure. No services started or needed cleanup. Client, packaging and integration checks remain separate.
- **1.3** Awaiting the hosted Windows run.
