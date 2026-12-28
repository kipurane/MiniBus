# Direct sends and SQL outbox delivery

Run this opt-in experiment from the repository root with the [local integration prerequisites](../README.md#run-local-integration-tests). If you accept the SQL Server and Service Bus emulator license terms, run

```sh
ACCEPT_EULA=Y python3 eng/benchmark_delivery.py
```

The runner builds in Release, starts a disposable Billing stack on free ports and removes its containers and volumes on exit. It clears inherited service targets. The benchmark creates a database on that stack and applies the shipped SQL scripts in filename order. Allow several minutes. A complete run prints 24 JSON objects among the build and container logs. Discard incomplete runs.

For Azure Functions scale-out and timer sizing, see [Testing a deployment](scaling-on-azure.md#test-a-deployment).

## Cross-process recovery

With the same prerequisites and license acceptance, run the correctness checks separately from the timing matrix.

```sh
ACCEPT_EULA=Y python3 eng/benchmark_delivery.py --correctness
```

The parent starts separate .NET processes on a disposable stack. The command fails on a missing checkpoint, an unexpected durable result or a timeout. Allow up to ten minutes for the executable, including broker lock expiry.

1. Two Billing deliveries carry the same ID. SQL must show the second worker waiting on the first worker’s lock. The parent kills the first before transaction commit and the second after commit, before completion. Both original sequence numbers must return and settle as duplicates. SQL must retain one inbox entry, one business effect and one outgoing operation.
2. A dispatcher pauses after Service Bus accepts its send. A competitor must find no work. The parent kills the sender and backdates the claim in the disposable database to simulate lease expiry. Two dispatchers race to reclaim it. Exactly one must replay the stored ID. Inventory must complete two distinct deliveries with one effect.
3. Two workers read the same missing saga and race to create it. Another pair races to update the same version. Each losing operation retries from a fresh read. The check requires one saga identity, four effects and a changed version at each successful write.

This exercises MiniBus SQL and transport APIs directly. The harness controls retry and settlement. It does not measure Azure Functions scale-out or test host retry policy.

## Workload

Both paths use MiniBus's Azure Service Bus transport and the emulator's Billing queue with broker duplicate detection disabled. Direct producers send immediately. Durable producers commit one inbox reservation and one outgoing operation per input. One SQL dispatcher claims up to 100 rows at a time and waits 5 ms between polls. The harness calls the transport and persistence APIs in process. Azure Functions startup, scaling and timer cadence are outside the measurement.

Each path warms up with five commands. Each measured case offers 100 logical commands, using either one or four producer workers and the same number of receiver workers. Each command increments a SQL saga counter in the transaction that reserves the consumer inbox ID. Unique keys create 100 sagas. Shared keys update one saga. A failed saga write can retry in a fresh transaction up to 50 times. The receiver completes the broker message after commit or duplicate recognition.

- **Steady** offers one command every 20 ms.
- **Burst** offers all commands together.
- **Fault** repeats the burst with two injected sender errors. Command 0 fails before send. Command 1 reaches the broker before its acknowledgement is discarded. Direct workers wait one second before retrying. The outbox schedules its first retry after one second while the dispatcher continues with other rows.

A fault run requires two attempts for each affected command, 101 successful settlements and one suppressed duplicate in the absence of lock loss. Every case reconciles successful sender calls with completions after dispatch finishes, checks one commit per input and reads the counters back from SQL. This counts sends acknowledged by the SDK, including the acknowledgement discarded by the fault injector. It cannot observe hidden retries inside the SDK. A missing delivery, unexpected effect or exhausted deadline fails the command. Each case has a 60-second deadline and the runner bounds the benchmark process to ten minutes.

## Reading the results

- Latency uses nearest-rank percentiles from scheduled arrival to first successful settlement per logical command. This includes producer queueing. A late retry of an already settled command can extend drain time beyond p99.
- Throughput divides logical commands by elapsed time through all sends, SQL dispatch acknowledgements and settlements. Recovery measures that same end point from the last scheduled arrival. For a burst this is the full drain time.
- Bytes per command use process-wide managed allocations during the timed interval, including SDK background work. Pool waits count blocked acquisitions from the harness's two open consumer SQL connections and sum their wait time across workers. They exclude SqlClient's internal producer pool. Retries count saga persistence retries. Lock losses count explicit broker message-lock-lost errors.
- Four seconds separate measured cases to reduce emulator throttling. Initial back-to-back bursts triggered namespace throttling and multi-second SDK retries. Repeat runs and check emulator logs before interpreting outliers. These local samples cannot predict Azure capacity or establish a production latency target.

## Local baseline

One run on macOS arm64 with .NET 10, Podman, SQL Server and the Service Bus emulator. All times are milliseconds. The waits column shows count and cumulative time.

| Load | Workers | Keys | Path | p50 | p95 | p99 | Ops/s | Bytes/op | Waits / ms | Saga retries | Recovery |
|---|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| steady | 1 | unique | direct | 88.2 | 127.5 | 129.46 | 49.96 | 44753 | 0 / 0 | 0 | 21.71 |
| steady | 1 | unique | outbox | 29.15 | 45.27 | 51.12 | 49.9 | 96018 | 0 / 0 | 0 | 23.94 |
| steady | 1 | shared | direct | 23.82 | 60.11 | 65.92 | 50 | 46019 | 0 / 0 | 0 | 19.92 |
| steady | 1 | shared | outbox | 27.88 | 32.41 | 40.18 | 49.8 | 98453 | 0 / 0 | 0 | 28.16 |
| steady | 4 | unique | direct | 21.06 | 26.13 | 31.6 | 50 | 44163 | 0 / 0 | 0 | 20.14 |
| steady | 4 | unique | outbox | 28.13 | 39.57 | 50.86 | 49.8 | 95470 | 0 / 0 | 0 | 27.9 |
| steady | 4 | shared | direct | 21.3 | 29.75 | 43.64 | 50 | 46101 | 0 / 0 | 0 | 19.87 |
| steady | 4 | shared | outbox | 26.7 | 31.11 | 51.1 | 49.8 | 98612 | 0 / 0 | 0 | 28.09 |
| burst | 1 | unique | direct | 982.04 | 1891.99 | 1987.81 | 49.82 | 43557 | 0 / 0 | 0 | 2007.28 |
| burst | 1 | unique | outbox | 925.73 | 1742.28 | 1810.92 | 54.69 | 75736 | 0 / 0 | 0 | 1828.41 |
| burst | 1 | shared | direct | 870.18 | 1700.69 | 1769.62 | 55.96 | 45605 | 0 / 0 | 0 | 1787.1 |
| burst | 1 | shared | outbox | 1004.06 | 1802.31 | 1873.63 | 52.87 | 77698 | 0 / 0 | 0 | 1891.26 |
| burst | 4 | unique | direct | 290.97 | 503.86 | 520.99 | 191.94 | 43936 | 46 / 183.33 | 0 | 521 |
| burst | 4 | unique | outbox | 396.98 | 674.02 | 699.58 | 142.94 | 78635 | 0 / 0 | 0 | 699.61 |
| burst | 4 | shared | direct | 515 | 977.16 | 1043.13 | 95.86 | 51789 | 81 / 643.74 | 23 | 1043.16 |
| burst | 4 | shared | outbox | 344.76 | 569.07 | 582.04 | 171.81 | 77746 | 0 / 0 | 0 | 582.05 |
| fault | 1 | unique | direct | 2958.09 | 3739.62 | 3811.8 | 26.12 | 43983 | 0 / 0 | 0 | 3828.44 |
| fault | 1 | unique | outbox | 1119.55 | 1950.88 | 2022.26 | 48.49 | 78312 | 0 / 0 | 0 | 2062.38 |
| fault | 1 | shared | direct | 2927.92 | 3772.49 | 3840.43 | 25.92 | 46075 | 0 / 0 | 0 | 3857.55 |
| fault | 1 | shared | outbox | 1060.45 | 1901.21 | 1969.62 | 49.83 | 80878 | 0 / 0 | 0 | 2006.83 |
| fault | 4 | unique | direct | 372 | 710.21 | 726.53 | 96.26 | 44534 | 28 / 117.3 | 0 | 1038.82 |
| fault | 4 | unique | outbox | 384.86 | 654.85 | 684.02 | 93.23 | 81835 | 0 / 0 | 0 | 1072.65 |
| fault | 4 | shared | direct | 579.9 | 964.49 | 991.55 | 96.07 | 51638 | 88 / 609.87 | 17 | 1040.93 |
| fault | 4 | shared | outbox | 376.27 | 624.04 | 636.93 | 89.11 | 85436 | 0 / 0 | 0 | 1122.22 |

All 24 cases recorded zero lock losses and zero duplicate effects. Each of the eight fault cases suppressed one duplicate. The other 16 cases saw none.

With four workers and unique keys, the direct burst drained in 521 ms versus 700 ms for the outbox. With one worker and the two injected failures, the same comparison was 3,828 ms versus 2,062 ms. Direct retries occupied the only producer worker twice. The SQL dispatcher could continue sending other rows during retry delays. With four workers, both fault cases with unique keys took just over a second even though p99 was below 730 ms. The last retry matters when assessing recovery.
