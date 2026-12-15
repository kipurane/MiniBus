# Tasks

## 1. Generated checklist

- [x] 1.1 Add the deployment checklist to the starter README. Compare queue, topic, connection setting, access and subscription ownership with a freshly generated project.
- [x] 1.2 Extend template verification to catch route drift. Test a mismatched destination and an unchanged offline starter with `./eng/verify-templates.sh`.

## 2. Deployment walkthrough

- [x] 2.1 Link the Billing and Inventory example from the checklist. Compare routes, triggers, subscription rules, timeouts and retry ownership against the sample configuration. Show how to catch a missing or shared retry destination even when local validation passes.
- [x] 2.2 Verify the packaged starter with `python3 eng/verify.py release` and confirm its checklist and links survive generation.

## Local verification

- **1.1 and 1.2** — `./eng/verify-templates.sh` packed and installed the starter, verified the generated table and rejected a stale topic in memory. The generated app built with zero warnings and errors. The temporary project was removed. `dotnet test tests/MiniBus.Templates.Tests/MiniBus.Templates.Tests.csproj` passed all three tests with no failures or skips.
- **Route drift** — In disposable copies, the verifier rejected six independent edits to the topic constant, queue constant, command route, trigger connection, queue access and subscription ownership. No Azure connection was used.
- **2.1** — Checked the [walkthrough](../../../samples/MiniBus.Samples.Billing.FunctionApp/README.md#service-bus-deployment-review) and its local links against both hosts, contract mapping, saga and emulator configuration. Billing alone consumes the retry queue. Inventory uses immediate retries. The emulator declares no custom Billing filter, and the sample sends receipts and schedules seven-day timeouts without providing consumers for those queues. Checks against a deployed namespace remain manual.
- **2.2** — `python3 eng/verify.py release` passed on .NET SDK 10.0.405 and Node 24.24.0. Clean and incremental packs took 38.60 s and 4.05 s. The clean consumer verified the generated checklist, walkthrough URL and local heading, then built against the packed dependencies. Publish and cleanup passed. The pull request workflow runs this command in the Release package consumers job.
