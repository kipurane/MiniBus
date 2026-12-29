# Monitor dispatcher health

Run one sampler per database and dispatcher scope, ideally in a separate process that stays up if dispatch stops. Use the same schema, table, exact endpoint name and claim lease as the worker. The sampler needs SELECT access to the outbox, including the retry columns from script 005.

Register SQL persistence and subscribe to the stable meters in your host. The OpenTelemetry SDK and exporter belong to the application.

```csharp
services.AddMiniBusSqlPersistence(connectionString, options =>
{
    options.DispatcherEndpointName = "Billing";
    options.OutboxClaimLeaseDuration = TimeSpan.FromMinutes(5);
});
services.AddOpenTelemetry().WithMetrics(metrics => metrics
    .AddMeter("MiniBus.Persistence.Sql", "MiniBus.Processing")
    .AddOtlpExporter());
```

Inject `SqlMiniBusOutboxHealth` into a timer function or worker. On each tick run `await health.SampleAsync(cancellationToken)`. Start with a 60-second interval. Avoid overlapping calls and measure scan cost on retained history before shortening it. No listener means no SQL call. A failed read propagates to the host. Report it through your scheduler, respect shutdown and retry on the next tick. Check sample time before interpreting cached values. Keep SQL and monitoring clocks synchronized.

## Stable SQL gauges

All names start with `minibus.sql_outbox.`. The only tag is `minibus.endpoint` from configuration. Leaving DispatcherEndpointName unset aggregates the whole table without that tag. Use resource labels to isolate databases and environments.

| Suffix | Unit | Meaning |
| --- | --- | --- |
| backlog | {operation} | Undispatched rows outside quarantine, including claims and delayed retries. Track change over time with delta. |
| oldest_eligible_age | s | Seconds since the oldest currently claimable row became eligible, accounting for retry time and lease expiry. Zero when none qualify. Scheduled delivery time belongs to the broker. |
| last_dispatch_time | s | Latest retained DispatchedUtc as Unix seconds. Zero means unknown, including after cleanup. |
| expired_claims | {operation} | Active backlog rows past the lease. |
| retries | {operation} | Backlog rows with a next attempt time, including due or reclaimed retries. Counts can overlap expired claims. |
| quarantined | {operation} | Undispatched rows excluded from automatic dispatch. |
| sample_time | s | SQL UTC observation time as Unix seconds, even for an empty table. |

## Prometheus and Grafana

1. Enable the [processing meter](../../src/MiniBus.AzureFunctions/README.md#processing-metrics) in the receiving host too. Failed complete and dead-letter operations count as settlement failures. Audit failures are separate. Successful processor dead letters measure arrivals. For net growth, map your broker export to a `servicebus_dead_letter_messages` depth gauge per endpoint, including zero when empty. Missing broker data should remain absent.
2. Check exported names. These examples use underscores, a seconds suffix for time and a total suffix for counters. Adapt them to your translator. Use one environment per data source or add matching resource selectors. Replace Billing in each file for each expected endpoint.
3. Load [alerts.yml](alerts.yml) via Prometheus rule_files. Tune the 300-second stall threshold, 180-second freshness limit, growth thresholds, windows and hold times to your SLO and export interval. Run `promtool test rules alerts.test.yml` here after editing. Route alerts through your own Alertmanager.
4. Import [Dispatcher](dispatcher.json) and [Settlement](settlement.json) into Grafana with Prometheus as the default data source. Start with observation age. If current, compare eligible age with last progress, then check retries and quarantine. Check broker depth alongside failed settlements before investigating redeliveries. Sparse counters may need two samples before increase can report a change.

## Detect downstream saturation

Load [pressure.yml](pressure.yml) alongside the dispatcher rules and import [Billing downstream pressure](pressure.json) into Grafana. Replace Billing throughout for a different endpoint. Scope each evaluation to one environment and one incoming queue or subscription. Keep the existing dispatcher sampler on the same timeline. A Billing input can generate several outgoing operations, so compare arrivals with completions on the **same input**.

### Export contract

Supply these example names through your own exporter or recording rules. MiniBus supplies the dispatcher gauges above. The additional signals below are application and broker inputs. Scrape at least once per minute with the same configured `minibus_endpoint` label. Omit unavailable observations, including cached values when collection fails. Fresh scrapes of cached data hide outages.

| Input | Observation |
| --- | --- |
| `queue_arrivals_total` | Queue-wide counter of messages admitted for delivery, excluding repeated delivery attempts. |
| `queue_completions_total` | Queue-wide counter of successfully acknowledged completes. Include idle samples. Count neither handler returns nor failed settlements. |
| `queue_active_messages` | Gauge of active messages on that entity. |
| `host_active_invocations`, `host_invocation_limit` | Per-worker gauges of occupied and configured concurrent slots for this endpoint. |
| `host_sql_pool_wait_seconds_total` | Per-worker cumulative seconds waiting for SQL pool slots. Concurrent waits add up. |
| `host_dependency_throttles_total`, `host_lock_losses_total`, `host_saga_conflicts_total` | Per-worker counters of explicit throttling responses, lost message or session locks and optimistic saga write conflicts. |

Publish exactly one stable series per queue input. Export real zeros during idle periods. Keep worker labels bounded and omit message IDs and saga keys. A gap in a diagnostic panel means unknown. Check worker coverage before interpreting sums.

The rules need two observations in three minutes and a latest sample under 90 seconds old for each queue input. Two minutes of missing or ambiguous inputs fire `MiniBusQueueTelemetryMissing`. With valid inputs, `MiniBusDownstreamSaturated` fires after two minutes of arrivals outpacing completions and rising depth over the three-minute window. Tune windows and hold times together. A flat queue with stuck work needs a separate age or depth alarm. Check dead letters too, since dropping work can reduce depth.

### Respond and verify recovery

1. Check queue readiness and SQL observation age first. Compare active slots with the limit. Rising waits or throttles suggest reducing producer load before adding concurrency. Inspect lock budgets and hot saga keys if losses or conflicts rise.
2. Cap producer admissions, restore the failing dependency and watch completions overtake arrivals. Keep monitoring the outgoing backlog and retries while the incoming queue drains. Restore traffic gradually once depth and resource pressure return to baseline.
3. Run `promtool test rules pressure.test.yml alerts.test.yml` here to replay the synthetic incident. At minute 3 completions stop while 60 messages arrive per minute. At minute 5 the alert fires. At minute 7 the fixture caps arrivals at 10 per minute and restores 70 completions per minute. The alert clears by minute 8 with 120 messages left. Depth reaches zero at minute 10. The rules only notify operators and never change producer limits.
