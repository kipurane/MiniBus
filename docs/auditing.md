# Auditing MiniBus

**Keep inbound auditing opt-in. Start with metadata only when you need a durable record of processing decisions.** For routine troubleshooting, use processing logs, traces and SQL state first. The most useful improvements are clearer capture settings, a way to match a record to its settlement attempt and visibility into storage latency.

## What evidence exists today?

| Question | Where to look | Limit |
| --- | --- | --- |
| What did the receiver decide? | The optional [inbound audit record](../src/MiniBus.Core/Auditing/MiniBusAuditRecord.cs) contains endpoint, message and correlation IDs, available causation, source delivery details, timestamp, outcome, filtered headers and recovery metadata. | A decision can survive a failed settlement. |
| Did settlement succeed? | Check `AuditOutcome`, `SettlementOperation` and `SettlementOutcome` in [terminal logs or traces](../src/MiniBus.AzureFunctions/README.md#settlement-failures). | A timeout can leave the broker result unknown. Diagnostics depend on collection and retention. |
| What work committed or dispatched? | Use [SQL timelines](../src/MiniBus.Tooling.Sql/SqlMiniBusToolingReader.cs) and [correlated diagnostics](../src/MiniBus.Tooling.Cli/README.md#correlate-processing-diagnostics). | SQL shows retained state. Its timeline marks the audit source unavailable. Verify business effects in the application's ledger. |
| Who requested shared tooling data? | [Shared Tooling Web](../src/MiniBus.Tooling.Web/ToolingAccessFilter.cs) awaits the host's `IMiniBusToolingAudit` before authorized reads. It records actor, role, environment, endpoint, operation and UTC time. | This covers authorized attempts. Denied requests, local mode and response results fall outside this hook. A missing or failing sink blocks the read with HTTP 503. |
| Who initiated recovery? | The [dead-letter journal](../src/MiniBus.Tooling.AzureServiceBus/README.md#reconcile-interrupted-recovery) tracks actor, reason and stages. The optional [SQL outbox recovery procedure](recover-outbox.md) records tickets, login and decisions in `MiniBus.OutboxRecovery`. | A requeue or send acknowledgement alone cannot establish downstream success. |

[Dependency audits](../README.md#dependency-audits) in the verification runner check software packages separately.

## How to interpret an inbound record

[MiniBusProcessor](../src/MiniBus.AzureFunctions/Processing/MiniBusProcessor.cs) awaits the configured `IMiniBusAuditWriter` before completing or dead-lettering the delivery. With no writer registered it skips record creation. There are four outcomes.

- `Completed` follows successful processing, including any processor-owned SQL commit.
- `SkippedDuplicate` means the inbox suppressed handler execution.
- `DelayedRetryScheduled` follows scheduling the copy and precedes completing the original.
- `DeadLettered` records the decision to dead-letter. Rejected malformed envelopes receive reduced metadata.

Immediate retries produce no separate audit records. Errors that propagate before the decision, including failed commits and failed scheduling, can leave no record. Without message actions, success and duplicate skips still reach the writer. The caller owns settlement.

**An audit failure prevents settlement and propagates to the caller.** It cannot undo a commit, direct send or scheduled copy. For example, SQL can commit and the Blob upload can fail. Redelivery with a retained inbox key can then leave only a `SkippedDuplicate` blob. Conversely, an upload followed by a completion timeout can leave both `Completed` and `SkippedDuplicate`. Count distinct business effects separately.

## Choose what to retain

Add these settings to the existing Functions registration and [register the Blob writer separately](../README.md#azure-storage-payload-persistence-and-audit-blobs).

```csharp
services.AddMiniBusAzureFunctions(options =>
{
    options.Audit.CaptureInlineBodies = false;
    options.Audit.CaptureClaimCheckedBodies = false;
    options.Recoverability.RedactExceptionMessages = true;
    options.SensitiveHeaders.Add("Session-Token");
});
```

By default the [record factory](../src/MiniBus.AzureFunctions/Processing/Pipeline/MiniBusAuditRecordFactory.cs) includes inline bodies and keeps claim-check references without copying resolved bytes. Enabling claim-checked capture copies available resolved content into the envelope. The storage options `AuditBodyCaptureMode` and `AuditClaimCheckedBodyCaptureEnabled` have no effect on these choices. Set both flags on the processor. [Exception redaction](../src/MiniBus.AzureFunctions/README.md#sensitive-data) also affects retries and dead-letter descriptions.

Metadata can still contain sensitive IDs, headers and payload locations. Restrict access and schedule cleanup. `AuditRetention` sets expiry metadata only. Manage payload retention separately. The [Blob writer](../src/MiniBus.Persistence.AzureStorage/BlobMiniBusAuditWriter.cs) uses a UTC date and audit ID in the path. Keep IDs unique across deliveries. MiniBus supplies no immutability guarantee.

## Performance and capacity

The writer buffers a UTF-8 JSON envelope, awaits `CreateIfNotExistsAsync` and then awaits `UploadAsync` for every record. This holds a processing slot and consumes message lock time after the processor-owned SQL transaction ends. Storage retries or throttling can delay settlement, increase redeliveries and generate more writes. Shared tooling adds a separate wait per authorized catalog endpoint, sequentially, on the HTTP request.

At fixed concurrency, estimate a throughput ceiling by dividing available processing slots by mean seconds per delivery. For example, 10 busy slots averaging 40 ms each could handle 250 deliveries/s. Adding 10 ms per audit reduces that ceiling to 200/s. This example assumes one attempt per delivery and no other bottleneck.

### Local delivery measurements

| 64 KiB input | p50 delivery | p95 delivery | Mean blob content |
| --- | ---: | ---: | ---: |
| No writer | 0.050 ms | 0.167 ms | 0 B |
| Metadata only | 10.973 ms | 14.754 ms | 926 B |
| Inline body | 11.127 ms | 15.473 ms | 88,348 B |

The main local latency increase came from enabling Blob writes. Omitting the body cut storage by about 99% while retaining both requests. The two audited modes had overlapping timings. The separate [encoding benchmark](performance-review.md#serialization-before-and-after) measured 0.852 µs for metadata and 16.189 µs with 64 KiB inline, excluding storage calls.

**Method.** A temporary [ProcessorHarness](../src/MiniBus.AzureFunctions.Testing/README.md) probe timed each awaited `DeliverAsync` at revision `4e730f2` on macOS 27.2.1 Arm64, .NET 10.0.16 Release with tiered compilation disabled. It used a prebuilt command containing one 65,536-character ASCII string, a no-op handler, no inbox and a recording broker. Each of three rounds rotated mode order and used a fresh harness per mode, 50 warm-ups and 300 timed deliveries in sequence. Each latency column reports the median of three per-round nearest-rank percentiles.

Azurite 3.38.0 on loopback logged 2,100 container requests and 2,100 uploads including warm-ups. The probe checked settlement counts, blob counts and the presence or absence of `bodyBase64` in a sample from each audited run. These results exclude a Functions host, SQL, real Service Bus locks and Azure network latency.

**Size by audited deliveries.** Base64 adds `4 × ceil(body bytes / 3)` bytes to the envelope for the encoded value. At 100 records/s the measured sizes imply about 8 GB/day for metadata or 763 GB/day inline, before replication and overhead. Multiply by retained days and budget separately for requests, retries and cleanup.

## Recommended improvements

1. **Make capture settings unambiguous.** Deprecate unused storage capture settings and test the public registration path against the stored JSON. Keep existing capture defaults compatible. Show metadata-only setup first.
2. **Link decisions to results.** Include the audit ID in terminal logs and traces so repeated deliveries can be distinguished. Keep IDs out of metric tags. Preserve unknown settlement results. Avoid a second mandatory write after settlement, when failure can no longer prevent completion.
3. **Measure and reduce storage waits.** The current `minibus.processing.operations` counter distinguishes audit success and failure. Add a writer duration histogram and envelope byte counts. Compare provisioning the container once against checking every write, including concurrent startup, deletion and recovery.
4. **Add durable history only for an identified gap.** For frequent lookups, consider an asynchronous, endpoint-scoped metadata index over existing blobs with explicit lag and retention. If every committed business change needs evidence, write a business audit row in the same SQL transaction and export later. This adds SQL work and export backlog but closes the commit-to-upload gap for enlisted changes. Keep required audits out of volatile queues.

Before rollout, compare all three modes under the same [hosted workload](hosted-delivery.md), payload distribution and concurrency. Include claim-check references, duplicate deliveries and a storage outage. Compare p50/p95/p99 through settlement, useful completions/s, lock losses, backlog drain, allocations and storage requests per outcome. Reconcile business effects and missing records after recovery.
