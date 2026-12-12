# Tasks

## 1. Handler operations

- [x] 1.1 Reproduce the issue with a processor test covering two direct commands, a publication and a scheduled timeout from a claim-checked retry. Verify identities, headers and deserialized bodies.
- [x] 1.2 Filter fresh operation headers in the received context. Run the direct test and verify a separately scheduled retry retains its body, reference and recovery metadata after a handler sends and fails.
- [x] 1.3 Exercise outbox capture, SQL serialization and repeated dispatch. Verify sibling inbox IDs, stable replay IDs, metadata and round-tripped bodies.
- [x] 1.4 Update guidance and backlog entries. Check the documented header behavior against the tests.

## 2. Integration

- [x] 2.1 Run the solution tests and record infrastructure skips or failures separately from regression results.

## Verification

The direct regression initially observed one distinct ID across four outgoing messages. After the fix, all three new acceptance tests passed, including repeated dispatch of SQL Server outbox rows.

With Podman SQL Server and Azurite, `dotnet test MiniBus.sln --no-restore --filter 'FullyQualifiedName!~ServiceBusEmulatorBillingWorkflowTests'` passed 540 tests with zero failures. Ten opt-in live Azure tests skipped. The filter excluded three scenarios because the Service Bus emulator was offline.
