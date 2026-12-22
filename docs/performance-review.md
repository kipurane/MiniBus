# MiniBus Core performance review

## Serialization before and after

At 64 KiB, direct UTF-8 output cut message serialization time by 55% and inline audit encoding time by 80%. The largest allocation reduction came from encoding a 256 KiB audit body directly from memory. It saved about 3.6 MiB per operation.

The baseline used the serializers from `434655f`. Both versions ran locally on macOS 27.2.1 Arm64, .NET 10.0.16, Release. Sizes describe an ASCII string in a single-property message. Audit input includes its JSON wrapper. Arrows show baseline → updated median. Percentages use unrounded observations.

| Operation | µs/op | Time saved | Allocated bytes/op | Allocation saved |
| --- | ---: | ---: | ---: | ---: |
| Audit metadata only | 0.891 → 0.852 | 4.4% | 1,416 → 920 | 35.0% |
| Serialize 1 KiB | 0.586 → 0.448 | 23.5% | 3,200 → 1,104 | 65.5% |
| Audit inline 1 KiB | 1.624 → 0.971 | 40.2% | 9,465 → 2,320 | 75.5% |
| Serialize 64 KiB | 35.571 → 15.889 | 55.3% | 204,271 → 65,616 | 67.9% |
| Audit inline 64 KiB | 81.350 → 16.189 | 80.1% | 582,556 → 89,321 | 84.7% |
| Serialize 256 KiB | 144.574 → 84.573 | 41.5% | 922,538 → 264,105 | 71.4% |
| Audit inline 256 KiB | 415.333 → 45.847 | 89.0% | 4,133,921 → 352,963 | 91.5% |

**Message serialization** (`serialize-messages-to-utf8`). [SystemTextJsonMessageSerializer](../src/MiniBus.Core/Serialization/SystemTextJsonMessageSerializer.cs) now calls SerializeToUtf8Bytes with the same declared type and options. [CoreMessageProcessingTests](../tests/MiniBus.Core.Tests/CoreMessageProcessingTests.cs) checks explicit-type round trips and exact UTF-8 bytes with Unicode, escaping, naming policy and an enum converter. Deserialization was unchanged and measured within 2% of baseline at all three sizes.

**Audit encoding** (`stream-audit-envelope-json`). [The envelope serializer](../src/MiniBus.Core/Auditing/MiniBusAuditEnvelopeJsonSerializer.cs) gives System.Text.Json nullable byte memory to encode as Base64 directly in the UTF-8 envelope. This avoids copying the body and building intermediate Base64 and JSON strings. The final envelope is still buffered. [AzureStoragePayloadStoreTests](../tests/MiniBus.Persistence.AzureStorage.Tests/AzureStoragePayloadStoreTests.cs) covers omitted, empty and binary bodies and metadata. JSON may now contain a literal plus sign where the previous writer escaped it as `\u002B`. Decoded Base64 values are unchanged. Capture and redaction remain in the [record factory](../src/MiniBus.AzureFunctions/Processing/Pipeline/MiniBusAuditRecordFactory.cs). Measurements exclude Blob upload.

## Remaining opportunity

The [backlog](../openspec/backlog.md#throughput-and-operations) tracks this lower-priority finding from the original review.

**Saga lookup.** With sagas enabled, [SagaRegistry](../src/MiniBus.Core/Sagas/SagaRegistry.cs) scans mapped types on every non-exact lookup. A miss took 157, 376 and 1,120 ns at 1, 16 and 64 types respectively, allocating 424 bytes each time. At 64 types a derived match took 1,151 ns and 624 bytes. An exact match took 10 ns and 48 bytes. These timings exclude persistence and handler execution.

## Reproduce

Run the [standalone benchmark](../tests/MiniBus.Performance/Program.cs) from the repository root on an idle machine.

```sh
dotnet build tests/MiniBus.Performance -c Release
for run in 1 2 3; do
    DOTNET_TieredCompilation=0 dotnet tests/MiniBus.Performance/bin/Release/net10.0/MiniBus.Performance.dll || exit 1
done
```

Each version completed 22 cases in each of three fresh processes. To reproduce the baseline, use the same benchmark with the two serializer source files from `434655f` in a separate worktree. The harness checks message round trips, UTF-8 reference bytes, decoded audit bodies and saga match counts. It warms each synchronous operation and doubles batch size until a batch takes at least 15 ms. It reports the median per-operation time across 11 batches, its reciprocal in operations per second and mean current-thread allocation. The tables and discussion use the median of three process results per metric.

Compare on the same runtime and hardware. Pool reuse and GC can affect allocations and timing. For example, 64 KiB serialization ranged from 34.6 to 39.6 µs before the change. Allocated bytes measure cumulative allocation, not peak memory. Timing stays outside CI pass criteria. For end-to-end throughput, dependency failures and SQL dispatch, see the [delivery workload matrix](architecture-review.md#bottlenecks-and-how-to-measure-them).
