# Tasks

## 1. Reference stack

- [x] 1.1 Compile both profiles and check routes, settings, grants, monitoring and benchmark limits.
- [x] 1.2 Test Billing identity selection and legacy settings.
- [x] 1.3 Document inputs, SQL, publication, doctor and removal. Test cleanup with owned and shared inventory.
- [ ] 1.4 Verify deployment and cleanup against live Azure with a shared control resource.

## Verification

- 1.1 — `python3 infra/test_stack.py` passed five tests with Bicep 0.50.24. TemplateTests.test_profiles compiled main.bicep and valid Billing and benchmark parameters, rejected missing, zero-cost and overlong bounds, checked the separate receiver and broker branches, role recipients and resource types. Inspected modules/host.bicep for conditional queue Listen and storage key resolution, SQL and monitoring settings, the dispatcher schedule and the absence of keys in outputs. Compared modules/broker.bicep with BillingTopology, SampleMessageIdentities and HostedDelivery/Measurement.cs. Spending and duration are supervised operator limits.
- 1.2 — `dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~BillingHostingTests` passed 17, failed 0, skipped 0. ConfigureServices_PrefersExplicitConnection resolves the registered client with missing, blank, explicit and malformed settings. ConfigureServices_RejectsMissingServiceBusSettings confirms failure without either setting. No token requests made.
- 1.3 — Reviewed infra/README.md against schema scripts 001–006, receipts.sql, SqlMiniBusPersistenceSessionFactory.ValidateSchemaAsync, the two Billing entry points and CLI doctor requirements. TemplateTests.test_worker_can_validate_schema_before_processing checks documented grants. CleanupTests.test_only_deletes_reviewed_stack checks CLI read and delete targets. test_refuses_changed_shared_empty_or_wrong_target and test_refuses_unconfirmed_children_even_with_matching_inventory verify no deletion on inventory drift, foreign scope or missing operator confirmation. Simulated CLI only.
- 1.4 — Open. No approved billable target, cost ceiling or time window supplied. Follow infra/README.md for both profiles, record the revision and deployment evidence, verify startup, doctor and removal with an independent shared control. Unmanaged child ownership requires operator inspection. No live deployment, deletion or hosted CI result claimed. Human coverage assessment pending.

Final local regression for 1.2 after review fixes — `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` (run ee5cc7ac9c47410d87dce7a1a1d583c0, 104 seconds) passed 915, failed 0, skipped 17 opt-in live Service Bus tests, no filtered exclusions. Verified 6 emulator, 13 SQL acceptance, 57 SQL Server, 22 tooling SQL and 10 Azure Storage integration cases. Owned local cleanup passed. The PR solution checks cover Billing tests. The Bicep and simulated cleanup tests were run separately locally.

PR #70 follow-up for 1.3 — Driver.RunAsync loads persisted counters through SqlSagaPersistence.LoadAsync after collecting receipts. TemplateTests.test_benchmark_driver_can_read_sagas_for_counter_verification failed before the documentation fix and passed with the SELECT-only grant on MiniBus.Sagas. All six offline tests passed via `python3 infra/test_stack.py`. Live permission checks remain part of 1.4.

Further PR #70 review, 1.1 and 1.3 — test_profiles checks guarded Billing references, mandatory startedUtc, entity-scoped Data Owner and distinct receiver and driver policies. The runbook passes the original timestamp through preview and deployment. The solution CI path now includes infra/test_stack.py. With Bicep, python3 eng/verify.py quick solution passed 80 Python and 807 .NET tests with zero failures or skips. The offline filter excludes infrastructure and live cases. Without Bicep, five infrastructure tests passed and only compilation skipped. Hosted scale behavior remains unverified under 1.4.
