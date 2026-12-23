# Tasks

## 1. Shared access

- [x] 1.1 Test scoped roles, denials, audit, redacted records and export through mapped endpoints.
- [x] 1.2 Document Entra hosting and verify managed identity reader registration.
- [x] 1.3 Show scope and available views in the browser and verify with React tests and a screenshot.

## Verification

- 1.1 — `dotnet test tests/MiniBus.Tooling.Web.Tests --no-restore` passed 64 with zero failures or skips. SharedToolingTests exercises mapped routes. Viewer_ConstrainsQueryAndRedactsProviderResults checks injected filters, case and trailing-space mismatches, list and detail redaction. Denied_NeverReads and ApiSurface_RejectsAnonymousRequestsOnEveryRouteByDefault cover role, transport, destination, aggregate and anonymous denials. MissingOrFailedAudit_BlocksRead checks both failure modes. Operator_PeeksOnlyMappedDestinationAfterAudit covers queue and subscription access. Administrator_ExportsOnlySafeColumns checks the exact JSON field set and endpoint boundary.
- 1.2 — ManagedIdentity_ResolvesReadersWithoutKeys passed in the same suite. Compiled the Tooling Web README's Entra host separately against the built assembly with Microsoft.Identity.Web 4.19.0, Azure.Identity 1.21.0 and Microsoft.Bcl.Cryptography 10.0.16 (zero warnings or errors). No tenant sign-in or live provider calls.
- 1.3 — Session_ReportsScope passed. `npm test` passed 13 including “labels the shared environment and hides unavailable views”. `npm run build` succeeded. Inspected [the production client in Chrome](shared.png) using synthetic session and record responses.
- `python3 eng/verify.py quick` passed 674 offline .NET tests, 59 Python runner tests and 13 client tests with no failures or skips. SQL Server, Azurite, emulator and live Azure fixtures were filtered out. Preflight found active sample consumers and an unready shared Azurite mapping. No local containers started. Hosted integration is separate.
- `python3 eng/verify.py release` initially omitted untracked source from its snapshot. After staging, the fresh run passed in 67 seconds including the consumer test (1 passed, 0 failed or skipped), publish and cleanup. Strict OpenSpec validation passed. Human coverage assessment and archival remain pending.
