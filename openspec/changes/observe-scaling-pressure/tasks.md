## 1. Saturation monitoring

- [x] 1.1 Add endpoint rules and verify outage, hold time, reduced load, recovery, isolation and missing observations.
- [x] 1.2 Correlate dispatcher and resource metrics in Grafana, validate queries and document exports and response.

## Verification

- **1.1** — In docs/monitoring, Promtool 3.5.0 `test rules pressure.test.yml alerts.test.yml` passed six new and three existing scenarios with zero failures or skips. The outage fixture keeps dispatch current and Inventory busy. Billing alerts at minute 5 after holding through minute 4. Simulated producer backpressure and restored completions clear it by minute 8 with 120 active messages, then zero at minute 10. Flat depth prevents paging. The stopped completion feed switches from saturation to missing telemetry, the absent exporter warns and the 30-second fixture isolates the 90-second freshness boundary. Overlapping arrivals initially hid a telemetry warning when one replica stopped. Counting series across the full rate window fixed that regression.
- **1.2** — Parsed pressure.json and checked all 14 panel expressions as temporary recording rules alongside pressure.yml and alerts.yml with Promtool 3.5.0 `check rules`. All 23 passed. Inspected eight panels against the [export and recovery guide](../../../docs/monitoring/README.md#detect-downstream-saturation). The scaling guide and Pages link to it. Containers ran without networking and were removed on exit.
- Strict OpenSpec validation passed. PR workflows do not run Promtool. Monitoring assets only. No runtime, SQL, broker or package changes. No solution or infrastructure tests, live Azure traffic, deployed exporters or Grafana rendering exercised. Human coverage assessment pending.
