# Tasks

## 1. Processor

- [x] 1.1 Reproduce repeated processing on timeout and lock loss with a focused processor test.
- [x] 1.2 Isolate settlement from recovery and document operation results. Verify one invocation, audit ordering, independent telemetry, duplicate and retry paths, dead-letter failure and cancellation in adapter tests.

## 2. Trigger ownership

- [x] 2.1 Update trigger attributes and guidance. Check generated queue and subscription source, sample metadata and starter output with tests and `./eng/verify-templates.sh`.
- [x] 2.2 Exercise the sample with a real Functions host and a local Service Bus emulator. Record observed settlement behavior.

## 3. Integration

- [x] 3.1 Run the solution tests and record infrastructure skips or exclusions separately.

## Verification

- Before the fix, both completion timeout and message lock loss invoked the handler twice. After the fix, both propagated the original exception with one handler invocation, one audit, one completion attempt and one failed attempt result. All 73 adapter tests passed.
- The 12 source generator tests and three template tests passed. `./eng/verify-templates.sh` built a fresh starter. The packed starter trigger and all three compiled sample bindings explicitly disable automatic completion.
- With Functions Core Tools 4.17.0, local Azurite and the Service Bus emulator, the [host check](../../../samples/MiniBus.Samples.Billing.FunctionApp/README.md#verify-manual-settlement) ran Billing and Inventory with SQL persistence disabled. Both hosts reported per-trigger overrides to false. One invoice produced one successful broker completion each for BillingInput, BillingEvents and InventoryInput. Processor tests injected the timeout and lock loss.
- After refreshing NuGet assets with `dotnet restore MiniBus.sln` following template verification, `dotnet test MiniBus.sln --no-restore` passed 549 tests including SQL Server, Azurite and all three emulator scenarios. Ten opt-in live Azure tests skipped. No filters or failures.
- Solution build and Release pack passed. The sample AppHost still reports NuGet advisories for Aspire and MessagePack. The repository workflows cover live Azure and SQL package consumption. The processor, wrapper and local host checks ran locally.
