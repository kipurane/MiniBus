## 1. Offline investigation

- [x] 1.1 Correlate structured attempts and outbox snapshots through five identifiers and test ordering, retries, trace links and isolation.
- [x] 1.2 Expose a bounded read-only command and test gaps, invalid inputs and identifier privacy.
- [x] 1.3 Document source configuration and limitations and verify the solution and packages.

## Verification

- 1.1 — `MiniBusDiagnosticTimeline.Find` indexes typed identifiers and follows parent edges. Five `Run_JoinsProducerReplayAndConsumer` cases start from different fields and verify six ordered events, unrelated-ID exclusion, retry headers, a scope trace link and two SQL claims using CLI-serialized outbox data. This exercises offline snapshots. It does not simulate broker acceptance or assert two sends.
- 1.2 — The same cases exercise aliases, explicit disclosure and exclusion of body, exception and SQL error text. `Run_ReportsMissingEvidenceWithoutDumpingInvalidInput` checks malformed lines, invalid trace, missing parent, missing outcome, absent SQL and empty results. `Run_DistinguishesUnconfirmedDispatchFromMissingConsumer` checks quarantine and dispatch without consumer evidence. `Run_RejectsInvalidFilesAndOptions` covers missing and oversized files, malformed SQL JSON, credentials in links, duplicate and invalid arguments. All use the public CLI with a settings callback that fails on access.
- 1.1 and 1.2 — `dotnet test tests/MiniBus.Tooling.Cli.Tests --no-restore --filter FullyQualifiedName~MiniBusDiagnosticsCliTests` passed all eight cases without failures or skips.
- 1.3 — Ran the CLI README example and observed the two correlated events and missing evidence. A .NET 10 console formatter dropped dictionary fields in a separate smoke test. Compiled the documented `docs/ProcessingJsonLines.cs` provider into a temporary .NET 10 host and verified the CLI read its structured dictionary, retained the activity trace and retry count and aliased the message ID.
- 1.3 — `python3 eng/verify.py quick` passed 693 .NET, 59 Python and 15 client tests and the client build. Zero failures or skips. The offline filter excludes infrastructure and live Azure cases. No runtime, SQL reader or broker changes. No local services started.
- 1.3 — The first release copy omitted untracked sources. After staging them, `python3 eng/verify.py release` passed five checks with zero failures or skips and successful cleanup in 65 seconds. Ran the extracted CLI package against the sample sink output and confirmed the same redaction, retry, trace and missing SQL evidence. Human coverage assessment and archival remain pending.
