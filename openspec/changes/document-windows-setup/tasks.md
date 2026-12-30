# Tasks

## 1. Windows setup

- [x] 1.1 Document installation, checkout, build, tests, Podman configuration and Aspire launch. Check PowerShell syntax, links and arguments against repository entry points.
- [ ] 1.2 Follow the guide from a clean Windows checkout and record versions, revision, test results, service readiness and teardown.

## Verification

- **1.1** — In the root [guide](../../../README.md#windows-setup-in-powershell), PowerShell 7.7.1 on macOS parsed all twelve fenced blocks with `System.Management.Automation.Language.Parser.ParseInput` without errors. Checked eight repository links on changed lines including the sample and Pages links. Compared tool versions with `global.json` and the Windows job in `.github/workflows/verify.yml`. Checked quick, preflight, integration and aspire arguments with `python3 eng/verify.py <mode> --help`. Compared the project path, HTTPS profile, license setting and schema resource with the AppHost launch settings and Program.cs.
- **1.1** — Before the seed and busy-port documentation edits, local `python3 eng/verify.py quick` passed on macOS with SDK 10.0.405. 84 Python, 813 offline .NET and 15 client tests passed, zero failures or skips. Client build passed. Five infrastructure fixtures and live Azure excluded. No services started or teardown needed.
- **1.2** — Pending Windows 11 x64 and Podman with Compose. Follow the guide on a clean checkout of this change. Record the SHA, OS and tool versions, build and test counts, isolated cleanup, dashboard schema and host states, and Ctrl+C shutdown. The Windows PR job runs quick only. Human coverage assessment pending.
- **1.1 review** — Added an isolated Aspire alternative for busy ports and interactive Billing seed steps. Rechecked parsing and links above. Executed the seed block with a dummy ServiceBus override and a PowerShell stand-in for dotnet. Verified the override was removed, the DLL exists and --seed was passed. Checked emulator fallback in BillingSampleServiceBusConnection.GetSeedConnectionString. No message sent.
- **1.1 Podman revision** — Rechecked PowerShell parsing and the simulated seed invocation. A simulated preflight confirmed both runtime variables selected Podman before invocation. On macOS, `podman machine list` showed a running machine, the host OS probe returned linux and `podman compose version` found podman-compose 1.6.0. With both runtime settings and license acceptance, `python3 eng/verify.py preflight` reported Podman, Compose, Functions, isolated integration and isolated Aspire ready. Default Aspire launch was blocked. No services started, tests run or cleanup required by preflight. The earlier quick results predate this documentation change.
