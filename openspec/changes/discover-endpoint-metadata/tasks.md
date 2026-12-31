## 1. Discovery

- [x] 1.1 Capture offline worker registrations and verify identity, inputs, handlers, mappings, persistence and ownership.
- [x] 1.2 Round-trip versioned declarations, reject unsafe or invalid data and verify replica comparison.
- [x] 1.3 Document export and verify local Web discovery, unavailable data and shared denial.

## Verification

Focused local checks after review passed with no failures or skips. Ran dotnet test for MiniBus.AcceptanceTests and MiniBus.Tooling.Core.Tests filtered to catalog cases and all MiniBus.Tooling.Web.Tests.

- 1.1 — EndpointCatalogTests (2) exercises DescribeMiniBusEndpoint against Billing SQL and direct Inventory without starting either. Export_DescribesWorkersWithoutStartingServices checks primary identities, queue, subscription, retry, handlers, saga, four route kinds, dispatcher, persistence and absent private settings. Discovery_RequiresStableIdentityAndUsesEffectiveScheduleDestination checks missing mapping, primary over alias, command precedence, sessions and open generic rejection.
- 1.2 — MiniBusEndpointCatalogTests (10) checks Export and Load for exact environment and endpoint grouping, order independence, destination and ownership conflicts, unknown version, malformed, duplicate and extra fields, null entries, credential labels and safe errors.
- 1.3 — Web suite (71) includes Catalog_ReadsLocalDeclarationsAndHandlesUnavailableFiles for the local API (404, malformed file 503, grouped conflicts 200 and deleted file 503), ApiSurface_RejectsAnonymousRequestsOnEveryRouteByDefault and Denied_NeverReads with a configuration probe preventing shared catalog reads. Tooling Core and Web READMEs describe export and local setup. No browser UI changed.

Both independent reviews rechecked the fixes. Standards review confirmed the component test placement, independent inputs and access probe. Spec review confirmed distinct dispatcher kinds, explicit open generic rejection, credential checks and Web conflict evidence. Human coverage assessment remains pending.

- 1.1–1.3 — `python3 eng/verify.py quick` passed 857 offline .NET, 96 Python and 16 client tests, zero failures or skips, plus the client build. The filter excludes infrastructure and live Azure. `python3 eng/verify.py release` passed clean and incremental packages, consumers, publish, lockfile and cleanup in 49 seconds.
- 1.1–1.3 — Shared ports were occupied. `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed 976, failed 0 and skipped 17 opt-in live Azure tests in 151 seconds including successful cleanup. Verified 13 emulator, 15 SQL acceptance, 58 SQL persistence, 23 SQL tooling and 10 Azurite cases. No required local checks blocked. PR workflows run quick, release and integration checks separately. Hosted results unverified.

### PR integration follow-up

[Job 163929923482](https://github.com/kipurane/MiniBus/actions/runs/52947856339/job/163929923482) on merge f775cc8 for 222e987 failed in SqlBackedBillingWorkflow_DrainsOutboxThroughServiceBusEmulator before processing. The seeded command was missing after 10 seconds. The cause was unconfirmed. The integration step now allows 90 seconds per emulator receive, beyond the Billing queue's one-minute lock. Local defaults and assertions are unchanged.

Verified the YAML setting is scoped to the integration step. All 40 runner tests passed with loopback access. With MINIBUS_SERVICEBUS_EMULATOR_RECEIVE_TIMEOUT_SECONDS=90 and ACCEPT_EULA=Y, `python3 eng/verify.py integration --isolated` passed 119 required tests (13 emulator, 15 SQL acceptance, 58 persistence, 23 tooling, 10 storage), failed 0 and skipped 0 in 179 seconds. Non-infrastructure and live Azure tests were excluded. Cleanup passed and preflight matched before and after. Hosted verification of this mitigation remains pending.
