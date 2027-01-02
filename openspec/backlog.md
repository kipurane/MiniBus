# MiniBus feature backlog

See the [project guide](project.md) for architecture and design decisions.

## Remaining feature backlog

### Production deployment priorities

Choose the first actionable item in order. When Azure runs are blocked, start with the [local deployment work](#local-deployment-work). For tooling work, start with [visual operations and system understanding](#visual-operations-and-system-understanding). [Windows verification](#first-class-windows-development-support) needs native hosts. Revisit [host-independent processing](#architecture-review-follow-ups) only when a second host has concrete requirements.

#### P0 — Deploy and validate on Azure

All four changes have local evidence. Keep each item open until the linked task has hosted evidence. Before billable runs, agree on isolated resources, a USD ceiling and duration, a cost alert and an independent cutoff. Include teardown in the budget and record actual costs and cleanup.

- [ ] **1. Verify the Bicep stack on Azure** (`provision-minibus-azure-stack`, [task 1.4](changes/provision-minibus-azure-stack/tasks.md#verification)). Select a subscription, region and Entra administrator. Follow the [runbook](../infra/README.md) for Billing and the benchmark in separate disposable groups. Verify scoped access, ordered SQL setup, startup, Billing delivery and `minibus doctor`. Confirm removal of owned resources and continued access to a shared control outside the stack.
- [ ] **2. Benchmark hosted delivery** (`benchmark-hosted-delivery`, [task 1.3](changes/benchmark-hosted-delivery/tasks.md#verification)). Run the [direct and durable matrix](../docs/hosted-delivery.md) on the isolated benchmark stack. Collect the [scaling measurements](#azure-scaling-roadmap) through downstream settlement.
- [ ] **3. Verify the hosted processing pipeline** (`verify-hosted-processing-pipeline`, [task 1.3](changes/verify-hosted-processing-pipeline/tasks.md#verification)). Match item 2's steady, burst and sender fault cases with generated Functions triggers, `MiniBusProcessor`, sample handlers and the outbox timer. Measure retries, duplicate suppression, settlement, business effects and drain after recovery. Report additional handler failures and timer outages separately.
- [ ] **4. Validate production hosting guidance** (`validate-hosting-guidance`, [task 1.3](changes/validate-hosting-guidance/tasks.md#verification)). Use results from 2 and 3 to [test scale limits, lease sizing and rollback](../docs/scaling-on-azure.md#check-the-reference-apps-before-scaling) for SQL Billing and direct Inventory. Publish reproducible settings and reconcile effects after rollback.

#### Local deployment work

These proposed changes can be verified without an Azure subscription. Record hosted results separately under P0.

- [x] **P1 · Publish a generated Billing worker for the hosted comparison** (`publish-generated-billing-worker`). [Verification](changes/publish-generated-billing-worker/tasks.md#verification) covers the [published worker and one timer](../docs/hosted-delivery.md#check-the-published-billing-hosts) on isolated local services. Each input has one generated trigger. Manual settlement, retry, duplicate suppression and scheduled drain passed. The receipt and Inventory commands prove dispatch only. The Azure comparison remains under item 3.
- [x] **P1 · Export processing health from the sample hosts** (`export-sample-processing-health`). [Setup](../src/MiniBus.Tooling.Cli/README.md#export-from-the-local-sample-workers) and [verification](changes/export-sample-processing-health/tasks.md#verification) cover atomic Billing and Inventory snapshots, safe IDs, measured zero, incomplete counts, retries, failures, staleness and recovery through doctor, health JSON and dashboard health.
- [x] **P1 · Make Inventory reservations durable across redelivery** (`persist-inventory-reservations`). [Verification](changes/persist-inventory-reservations/tasks.md#verification) covers concurrent workers, interrupted settlement, restart and conflicting details. Enable [SQL reservations](../samples/MiniBus.Samples.Inventory.FunctionApp/README.md#durable-reservations) for the [one-reservation-per-invoice trial](../docs/scaling-on-azure.md#check-the-reference-apps-before-scaling). The local log and showcase remain separate.
- [x] **P2 · Process Billing payment timeouts** (`consume-billing-timeouts`). [Verification](changes/consume-billing-timeouts/tasks.md#verification) covers the generated `billing-timeouts` receiver, [permissions and retry routing](../samples/MiniBus.Samples.Billing.FunctionApp/README.md#service-bus-deployment-review), seven-day default and accelerated SQL outbox delivery. Only the matching saga completes. Duplicate and unmatched timeouts leave state unchanged.

#### P1 — Recover messages and upgrade safely

- [x] **5. Recover dead letters for session-enabled queues** [Verification](changes/recover-session-dead-letters/tasks.md#verification) (`recover-session-dead-letters`). Extend [single-message recovery](#production-tooling) to session-required destinations. Preserve the broker session key and inbox identity, reject missing or invalid keys and explain replay ordering limits. Test concurrent consumers, lock loss and interrupted recovery without repeating acknowledged sends.
- [x] **6. Verify rolling upgrades and rollback** [Verification](changes/verify-rolling-upgrades/tasks.md#verification) (`verify-rolling-upgrades`). Run old and new workers together across contract and SQL schema changes. Process pending outbox rows and resume persisted sagas through upgrade and rollback. Verify business effects and duplicate suppression. Document safe deployment order and changes that prevent rollback.
- [x] **7. Support producer idempotency keys.** [Verification](changes/support-producer-idempotency/tasks.md#verification) covers [keyed SQL enqueues](../src/MiniBus.Persistence.Sql/README.md#producer-idempotency). Let SQL producers supply an optional key scoped to the producer and business operation. Atomically deduplicate enqueues in the caller's transaction. Return the original outgoing ID for an identical retry and reject conflicting reuse. Test concurrent calls, rollback, lost commit acknowledgement and key expiry.
- [x] **8. Diagnose gaps in duplicate protection.** [Verification](changes/diagnose-duplicate-protection/tasks.md#verification) covers [doctor](../src/MiniBus.Tooling.Cli/README.md#deployment-doctor) warnings for disabled inboxes and broker duplicate detection. Doctor compares inbox retention with the declared maximum retry and manual recovery window. Tests cover sufficient and short retention, missing settings and unavailable broker access. Unknown protection is reported separately from disabled settings.

The [architecture review](../docs/architecture-review.md) records the findings behind earlier reliability and tooling priorities. Keep [deferred features](#deferred-feature-backlog) separate from the active plan.

### Architecture review follow-ups

- [x] **P1 · Align SQL retention, replay and tooling identity semantics** [Verification](changes/align-sql-retention-and-replay/tasks.md#verification) (`align-sql-retention-and-replay`). Prevent cleanup from admitting a redelivery whose deterministic outgoing IDs still conflict with retained outbox rows. Test unequal retention windows, disabled outbox cleanup and interruption between deletes. Verify that tooling filters and timelines distinguish IDs differing by case, accents or trailing spaces across database collations, including paged results.
- [x] **P1 · Verify rolling upgrades with independently versioned assemblies** [Verification](changes/verify-versioned-worker-upgrades/tasks.md#verification) (`verify-versioned-worker-upgrades`). Extend the [rolling upgrade rehearsal](../tests/MiniBus.AcceptanceTests/README.md#rolling-upgrades) with separately built worker versions. Drain pending operations and resume the same sagas through upgrade and rollback. Verify stable saga IDs and no duplicate business effects. Detect incompatible assembly-qualified saga keys before deployment and document the migration path.
- [x] **P2 · Centralize message identity, correlation and outgoing payload preparation** (`centralize-message-preparation`). [Verification](changes/centralize-message-preparation/tasks.md#verification) covers [identity and header rules](../src/MiniBus.AzureServiceBus/README.md#message-identity-and-replay), delayed retries and direct versus SQL send, publish and schedule with missing correlation, mutable payloads and claim-check references.

The [review of d3b92a0](../docs/architecture-review.md#architecture-follow-ups) identified five items. The SQL changes address the two high-priority risks. Showcase submission recovery and dead-letter recovery status are complete. Host-independent processing is conditional on a second host.

#### High priority

- [x] Reject unhandled commands, preserve audit correlation and snapshot SQL outgoing payloads ([processor regressions](changes/fix-processing-guarantees/tasks.md)).

- [x] **Align SQL identity comparisons** [Verification](changes/align-sql-identity-comparisons/tasks.md#verification) (`align-sql-identity-comparisons`). Define equality for endpoint names, inbox IDs and saga keys across schema constraints, lookups and dispatcher filters. Plan upgrades for existing databases. Test case, accents, trailing spaces and exact duplicates on case-sensitive and case-insensitive SQL databases. Verify handler invocation and saga selection.
- [x] **Encode outgoing identity fields unambiguously** [Verification](changes/disambiguate-outbox-identities/tasks.md#verification) (`disambiguate-outbox-identities`). Replace delimiter joining for handler-generated IDs. Test distinct field tuples containing pipes, stable IDs on replay and upgrades with pending rows. Preserve stored IDs and document compatibility for reprocessing older inputs.

#### Medium priority

- [x] **Recover interrupted showcase submissions** [Verification](changes/recover-showcase-submissions/tasks.md#verification) (`recover-showcase-submissions`). Make order creation and the intent to send durable together. Evaluate the SQL producer outbox. Exercise failure before send, lost acknowledgement and restart. Show unresolved submissions and let the presenter continue safely without duplicating an invoice.
- [x] **Expose dead-letter recovery status** [Verification](changes/expose-dead-letter-recovery-status/tasks.md#verification) (`expose-dead-letter-recovery-status`). Provide an authorized, read-only status query in tooling. Move journal parsing out of the showcase. Test missing, unreadable, uncertain, acknowledged and completed records after restart. Keep settlement evidence separate from reservation evidence.
- [ ] **Evaluate host-independent processing** (`evaluate-host-independent-processing`). When a second host is proposed, map what it shares with the Functions pipeline. Record whether extraction is warranted. Verify equivalent retry scopes, duplicate handling, commit order and settlement behavior before moving orchestration. Keep Azure SDK types out of Core.

### Visual operations and system understanding

Help a developer discover how endpoints connect and an operator follow a failed order from the system map to the relevant records. Priorities here apply within tooling. Work from top to bottom within each phase. UI numbers are stable references.

Extend [Tooling Core](../src/MiniBus.Tooling.Core) and [Tooling Web](../src/MiniBus.Tooling.Web/README.md). Keep the catalog usable without a running broker, SQL or a monitoring backend. Add observations independently, with source, time, scope and any truncation. Distinguish declared routes, observed traffic and confirmed business effects. Keep inspection read-only and retain the [recovery safeguards](#production-tooling).

#### P0 — Assess duplicate risk before quarantine recovery

- [x] **UI-27 · Show duplicate risk in the quarantine recovery preview.** The [local read-only view](../src/MiniBus.Tooling.Web/README.md#quarantine-duplicate-risk) compares supplied broker and ledger confirmations with current inbox evidence for authorized receivers by stored outgoing ID. [Verification](changes/preview-quarantine-risk/tasks.md#verification) covers a crash after acceptance, mixed outcomes, expired history and restricted access. Follow the [recovery guide](../docs/recover-outbox.md) before any requeue. UI-23 remains separate.

#### P0 — Discover the system and inspect an endpoint

- [x] **UI-01 · Endpoint metadata and discovery.** [Export a versioned catalog](../src/MiniBus.Tooling.Core/README.md#export-an-endpoint-catalog) from worker declarations and [inspect it locally](../src/MiniBus.Tooling.Web/README.md#local-endpoint-catalog). [Verification](changes/discover-endpoint-metadata/tasks.md#verification) covers stable identities, handlers, inputs, routes, persistence, dispatcher ownership, environment-scoped replicas, conflicts and secret exclusion.
- [x] **UI-02 · Bounded contexts.** [Add optional context, description, owner and tags](../src/MiniBus.Tooling.Core/README.md#add-business-context) and browse the [local catalog](../src/MiniBus.Tooling.Web/README.md#local-endpoint-catalog) grouped or flat, including ungrouped endpoints. [Verification](changes/group-endpoints-by-context/tasks.md#verification) covers unchanged routing, persistence keys and permissions across context moves.
- [x] **UI-03 · Endpoint directory.** [Verification](changes/browse-endpoint-directory/tasks.md#verification) covers both layouts and [optional activity snapshots](../src/MiniBus.Tooling.Web/README.md#directory-activity). Search by endpoint or owner and filter by context, tag and health. Show recent activity when available. Keep endpoints with no observations discoverable and distinguish them from measured inactivity.
- [x] **UI-04 · Interactive system map.** [Verification](changes/explore-system-map/tasks.md#verification) covers the [local catalog map](../src/MiniBus.Tooling.Web/README.md#system-map). Expand contexts, select endpoints and follow directed commands, event subscriptions and scheduled messages. Show fan-out, self-subscriptions and destinations without declared consumers. Offer equivalent keyboard navigation through a route list.
- [x] **UI-05 · Endpoint pages.** [Verification](changes/inspect-endpoint-pages/tasks.md#verification) covers [local endpoint pages](../src/MiniBus.Tooling.Web/README.md#endpoint-pages). Give each endpoint a stable environment-scoped link. Show dependencies, handlers, effective settings and available health evidence. Open filtered inbox, outbox, saga and dead-letter views where ownership is established. Verify a producer, a SQL endpoint and a direct consumer expose different capabilities.
- [x] **UI-06 · Shared access across endpoints.** [Verification](changes/authorize-shared-catalog/tasks.md#verification) covers the opt-in [shared catalog](../src/MiniBus.Tooling.Web/README.md#shared-catalog), endpoint roles and audit before reads. Hidden endpoints stay out of connections, totals, searches and bookmarks. Records and exports remain scoped to the host endpoint. Shared catalog access is disabled by default.

**First local milestone.** Run UI-01 through UI-05 against the [Showcase](../samples/MiniBus.Samples.Showcase/README.md). Follow Showcase → Billing → Inventory, locate the failed reservation and inspect the matching dead letter. Repeat with telemetry disconnected. The map must still explain the configured routes. Keep this milestone local until UI-06 passes.

#### P1 — Monitor delivery and investigate incidents

- [x] **UI-07 · Live monitoring.** [Verification](changes/monitor-live-health/tasks.md#verification) covers opt-in [Health refresh](../src/MiniBus.Tooling.Web/README.md#operational-health) with bounded intervals, pause and resume, serialized reads, late responses, stalled processing exports, independent SQL outages and recovery.
- [x] **UI-09 · Message journeys.** [Verification](changes/inspect-message-journeys/tasks.md#verification) covers [local timeline comparisons](../src/MiniBus.Tooling.Web/README.md#message-journeys) with processing diagnostics and Showcase snapshots. Follow branches, retries, settlement and replay across endpoints. The Showcase outage and recovery confirm one reservation and unchanged Billing effects. Missing evidence and ambiguous IDs are flagged.
- [x] **UI-12 · Dead-letter investigation.** [Verification](changes/investigate-browser-dead-letters/tasks.md#verification) covers [browser failure groups](../src/MiniBus.Tooling.Web/README.md#dead-letter-samples) by destination, contract and sanitized reason, UTC enqueue hours, representative metadata and trace links. Sample size and independent DLQ depth remain separate.
- [x] **UI-13 · Outbox and dispatcher monitoring.** [Health](../src/MiniBus.Tooling.Web/README.md#outbox-progress) shows backlog, oldest eligible age, progress, retained dispatch rate, expired claims, retries and quarantine with affected examples. [Verification](changes/monitor-outbox-in-browser/tasks.md#verification) covers a stopped dispatcher, subsequent drain and unknown rates without sufficient samples.
- [ ] **UI-23 · Retry one quarantined outbox operation.** From UI-13, require the UI-27 risk assessment before confirmation and requeue one operation through the [restricted SQL procedure](changes/recover-quarantined-outbox-operations/tasks.md). Preserve dispatch identity and show requeue and delivery separately. Keep UI-23 through UI-26 disabled by default and enforce the [production recovery safeguards](#production-tooling) server-side. Test denied access, stale previews and repeated confirmation.
- [ ] **UI-24 · Resubmit one dead letter.** From UI-12, preview the eligible DLQ head and destination using the [host recovery action](changes/resubmit-dead-letter-messages/tasks.md). Preserve session requirements and isolate the failed subscription. Reject a changed head and show the journal outcome before allowing another attempt.
- [ ] **UI-25 · Retry selected messages.** After UI-23 and UI-24, add checkboxes for eligible outbox operations or dead letters within one source. Require a reason and confirm the exact count and destination. Process a bounded batch with concurrency checks and durable per-message audit results. Test partial failure and interrupted batches. Never consume an unselected DLQ head to reach a selection.
- [ ] **UI-26 · Retry a filtered group.** Extend UI-25 to a filtered outbox result or UI-12 failure group by endpoint, contract and reason. Freeze the eligible IDs at preview, show exclusions and truncation, and require confirmation of the bounded count. Verify that new matches stay untouched and changed records are reported as skipped.
- [ ] **UI-14 · Configuration drift.** Present [doctor results](../src/MiniBus.Tooling.Cli/README.md#deployment-doctor) beside affected routes and endpoints. Compare declared and deployed queues, filters, session modes and dispatcher assignments. Distinguish confirmed drift from missing permissions or evidence.
- [ ] **UI-10 · Message contract explorer.** From a route, inspect the stable identity, aliases, available schema versions, producers and consumers. Find a renamed contract through a legacy identity and flag unresolved mappings without displaying payloads.
- [ ] **UI-11 · Saga monitoring.** Surface [saga diagnosis](changes/diagnose-stalled-sagas/tasks.md#verification), redacted stages, recorded transitions, timeout deadlines and completion. Distinguish a scheduled timeout from a handled one. Show gaps when only current state survives.
- [ ] **UI-08 · Performance trends.** Use a configured history source for throughput, processing p50/p95/p99, retries, failures and duplicate suppression. Compare arrivals and settlements on the same input. Exercise the [saturation and recovery example](../docs/monitoring/README.md#detect-downstream-saturation) and preserve missing intervals.

#### P2 — Understand change and business impact

- [ ] **UI-20 · Infrastructure explorer.** Connect catalog entries to queues, topics, subscriptions, SQL stores, dispatchers and Blob dependencies. Show shared ownership, unmatched resources and incomplete inventory without exposing credentials.
- [ ] **UI-21 · Architecture documentation export.** Generate deterministic Mermaid and Markdown from authorized catalog entries. Test context grouping, escaped labels and readable route changes in a version-control diff.
- [ ] **UI-16 · Dependency impact analysis.** Use the map and contract explorer to trace direct and indirect consumers of a selected endpoint or contract. Handle cycles and fan-out. Label potential impact separately from observed failures.
- [ ] **UI-15 · Business process explorer.** Let applications describe cross-endpoint milestones and supply redacted outcome evidence. Use UI-09 to show completed, waiting, failed and unknown steps for one order. Verify receipt dispatch alone cannot confirm customer delivery.
- [ ] **UI-22 · External observability integration.** Open scoped traces and dashboards in configured OpenTelemetry viewers, Grafana and Application Insights. Preserve environment and time range, validate destinations and handle unavailable providers without breaking local inspection.
- [ ] **UI-17 · Deployment history and comparison.** Compare versioned catalog snapshots, contract and route changes, effective settings and performance windows across deployments. Show mixed versions during rollout and identify rollback.
- [ ] **UI-18 · Incident timeline.** Align deployment events, outages, queue growth, retries and recovery across affected endpoints. Show gaps and clock discrepancies. Verify the timeline distinguishes service restoration from backlog drain.
- [ ] **UI-19 · Custom operational dashboards.** Save role-specific layouts, selected contexts, metrics and time ranges. Recheck permissions on reopen and handle removed endpoints or providers without leaking previous results.

### Production tooling

Use the [shared tooling core](#tooling-and-local-operations) for consistent CLI and web results. Keep inspection read-only and expose recovery through separate, explicitly authorized actions.

#### P0 — First production deployment

- [x] **1. Show outbox recovery states** [Verification](changes/expose-outbox-recovery-state/tasks.md#verification) (`expose-outbox-recovery-state`). Distinguish pending, claimed, retry scheduled, retry due, expired claim, quarantined and dispatched operations in filters, summaries and details. Show endpoint, attempts, next retry, quarantine time, claim age and sanitized failure category. Report expiry as unknown when the dispatcher lease is unavailable.
- [x] **2. Monitor dispatcher health** [Verification](changes/monitor-dispatcher-health/tasks.md#verification) (`monitor-dispatcher-health`). Publish OpenTelemetry metrics with bounded dimensions for backlog growth, oldest eligible age, last successful dispatch, expired claims, retries, quarantine and settlement failures. Supply configurable alerts and example dashboards covering stalled work, dead-letter growth and missing telemetry.
- [x] **3. Add an operational health dashboard** [Verification](changes/add-operational-health-dashboard/tasks.md#verification) (`add-operational-health-dashboard`). Show per-endpoint dispatch progress, queue and subscription depth, dead letters, processing failures, retries and overdue sagas. Link warnings to affected records. Show freshness and distinguish unavailable data from zero in both the UI and `minibus health --format json`.
- [x] **4. Check deployed environments** [Verification](changes/validate-deployed-messaging-environment/tasks.md#verification) (`validate-deployed-messaging-environment`). Add a read-only `minibus doctor` command to check SQL schema and indexes, broker topology and filters, dispatcher ownership, orphaned endpoints, retry and retention settings, claim-check access, permissions and telemetry. Report checks blocked by missing privileges separately from failures.
- [x] **5. Protect recoverable work during cleanup** [Verification](changes/protect-recoverable-work-from-cleanup/tasks.md#verification) (`protect-recoverable-work-from-cleanup`). Preview deletion counts and flag scheduled retries and quarantined operations at risk. Protect them by default. Test cleanup during outages and at production volumes, including completed sagas, orphaned payloads, scheduled delivery and inbox replay windows.
- [x] **6. Secure shared tooling access** [Verification](changes/secure-shared-tooling-access/tasks.md#verification) (`secure-shared-tooling-access`). Required for shared hosting. Provide an Entra ID hosting example, managed identities for providers, endpoint-scoped viewer, operator and administrator permissions, visible environment labels and audited sensitive access. Redact exports and keep message bodies and full saga state hidden by default.
- [x] **7. Bound operational queries** [Verification](changes/bound-operational-queries/tasks.md#verification) (`bound-operational-queries`). Measure SQL plans and logical reads for recent records, correlation searches and cleanup before adding indexes or pagination. Bound broker enumeration, add stable cursors and mark truncated results. Support browser filters by endpoint, message type, status and time, message ID search, saved searches, shareable links and sanitized exports.
- [x] **8. Recover quarantined outbox operations** [Verification](changes/recover-quarantined-outbox-operations/tasks.md#verification) (`recover-quarantined-outbox-operations`). Document and test a restricted procedure to requeue one operation after fixing its cause. Preserve dispatch identity and check for concurrent changes. Exercise a crash after broker acceptance and verify how operators detect possible duplicate effects.

For every recovery action, require authorization, a preview, a reason, confirmation, concurrency checks, bounded execution and a durable audit record with per-message outcomes. Define how message identity, inbox deduplication and business idempotency interact before enabling retries.

#### P1 — Incident investigation and recovery

- [x] **9. Correlate processing diagnostics** [Verification](changes/correlate-processing-diagnostics/tasks.md#verification) (`correlate-processing-diagnostics`). Choose the first local structured log source, such as JSON files or OpenTelemetry collector output. Trace one workflow across producer, SQL replay and consumer using message, correlation, causation, trace and saga IDs. Show attempts, retries and trace links, mark gaps in history and make business identifiers opt-in.
- [x] **10. Group dead-letter failures** [Verification](changes/group-dead-letter-failures/tasks.md#verification) (`group-dead-letter-failures`). Group by sanitized reason, message type and endpoint. Show observation times, trends, delivery counts where available, representative samples and links to traces and troubleshooting guidance. Distinguish bounded samples from complete counts.
- [x] **11. Diagnose stalled sagas** [Verification](changes/diagnose-stalled-sagas/tasks.md#verification) (`diagnose-stalled-sagas`). Compare age and last update with per-type expectations. Show related messages, known timeouts, concurrency conflicts, missing-saga events and application-provided redacted summaries.
- [x] **12. Resubmit dead-lettered messages** [Verification](changes/resubmit-dead-letter-messages/tasks.md#verification) (`resubmit-dead-letter-messages`). Apply the P0 recovery safeguards to one message at a time. Test duplicate suppression, partial failure and recovery of a failed subscription without repeating work at healthy subscribers.

Exercise incident scenarios across these changes. Stop a dispatcher, interrupt Service Bus, deploy an incompatible contract, exhaust retries and stall a saga. Verify operators can identify affected work and confirm recovery.

- [x] **Distinguish stale processing telemetry during outages.** [Verification](changes/flag-stale-processing-telemetry/tasks.md#verification). Interrupt SQL and telemetry separately to check that missing evidence never appears healthy. Flag stalled exports and confirm recovery after refresh.

### Interactive showcase

- [x] [Demonstrate order processing and single-message recovery](changes/add-interactive-showcase/proposal.md). The [presenter walkthrough](../samples/MiniBus.Samples.Showcase/README.md) and [verification evidence](changes/add-interactive-showcase/tasks.md#verification) cover both orders, the Inventory outage and recovery. Track [additional scenarios](#interactive-showcase-follow-ups) separately.

Keep the five-minute script unchanged. Offer these optional steps in Technical details, update the presenter guide and extend the [browser verification](../samples/MiniBus.Samples.Showcase/README.md#verify-the-browser-workflow) for each. Keep credentials server-side and verify the original walkthrough still works without optional diagnostics.

- [ ] **P1 · Inspect a failed reservation in Tooling Web.** Open the selected order’s correlation timeline and configure [read-only dead-letter inspection](../src/MiniBus.Tooling.Web/README.md#dead-letter-samples) for the isolated Inventory queue. Verify the failed order matches and the first order does not. Repeated peeks must leave the message available for presenter recovery. Show one reservation after recovery even if the peek is unavailable.
- [ ] **P1 · Let the payment deadline expire.** [Billing now handles timeouts](changes/consume-billing-timeouts/tasks.md#verification). Offer a short deadline for an opt-in showcase run while retaining the seven-day default. Show when the timeout is scheduled and when Billing records payment expiry and completes the matching saga. Verify another invoice stays active and the existing reservation remains unchanged.
- [ ] **P2 · Explain the order route.** Export the session’s Showcase, Billing and Inventory declarations to the [local endpoint catalog](../src/MiniBus.Tooling.Web/README.md#local-endpoint-catalog). Use the [UI-01 through UI-05 milestone](#visual-operations-and-system-understanding) for navigation. Show who dispatches the Showcase outbox and where the Inventory command goes. With telemetry disconnected, keep declared routes visible and use order records to confirm actual processing.

### Development and verification improvements

#### Synthetic workloads

Follow the [synthetic workloads proposal](changes/synthetic-workloads/proposal.md) in priority order. Keep large runs opt-in.

- [ ] **P1 — Generate deterministic smoke and demo profiles.** Verify linked Billing and Inventory outcomes on an isolated stack. [Tasks 1.1–1.3](changes/synthetic-workloads/tasks.md#1-p1-smoke-and-demo-profiles)
- [ ] **P1 — Populate historical data for Tooling.** Exercise filters, pagination and timelines over realistic SQL history. [Tasks 2.1–2.2](changes/synthetic-workloads/tasks.md#2-p1-historical-data)
- [ ] **P2 — Extend benchmarks with configurable live workloads.** Control traffic and reconcile delivery effects per input. [Tasks 3.1–3.2](changes/synthetic-workloads/tasks.md#3-p2-live-workloads)
- [ ] **P2 — Report performance and compare baselines.** Compare equivalent runs and flag incomplete results. [Tasks 4.1–4.2](changes/synthetic-workloads/tasks.md#4-p2-reports-and-baselines)
- [ ] **P3 — Test stress, soak and degradation.** Measure saturation, sustained resource use and recovery after disruption. [Tasks 5.1–5.2](changes/synthetic-workloads/tasks.md#5-p3-stress-and-soak)

#### First-class Windows development support

- [x] **Run Windows CI on pull requests.** The `windows-latest` job in [pull request checks](../.github/workflows/verify.yml) restores and builds the solution and runs the infrastructure-free unit tests. [Verification](changes/run-windows-pr-checks/tasks.md#verification).
- [x] **Support native Windows verification.** The [shared Python runner](../eng/verify.py) runs without Bash on Windows. The Windows job tests paths containing spaces, failure propagation, cancellation and child process cleanup. [Verification](changes/support-native-windows-verification/tasks.md#verification).

Prioritize the other active backlog items before taking on further Windows work.

- [ ] **Verify Docker Desktop integration on Windows** ([task 1.2](changes/verify-windows-docker-desktop/tasks.md#verification)). Follow the [isolation procedure](../README.md#verify-docker-desktop-isolation-on-windows) with Linux containers alongside shared Billing. Record versions, revision and required SQL Server, Azurite and emulator results with no skips. Verify cleanup removes only owned resources and shared services stay ready without restarting.
- [ ] **Verify the PowerShell setup guide on a clean Windows checkout** ([task 1.2](changes/document-windows-setup/tasks.md#verification)). Follow the [published guide](../README.md#windows-setup-in-powershell). Record versions, revision, build and test results, direct Aspire launch with the Podman default and Docker override, service readiness and teardown.

#### Completed verification improvements

The six original verification improvements and [verification follow-ups](#verification-follow-ups) are complete. [Endpoint configuration validation at startup](#developer-experience) is also complete.

- [x] Add report-only [`./eng/test-integration.sh --preflight`](../README.md#run-local-integration-tests). [Verification](changes/integration-preflight/tasks.md#verification) covers tool and runtime checks, service readiness, port ownership, integration and Aspire predictions, recovery guidance and credential suppression.
- [x] [Audit direct and transitive NuGet and tooling npm dependencies](../README.md#dependency-audits) on pull requests and a weekly schedule. [Verification](changes/audit-dependencies/tasks.md#verification) covers platform-specific Dashboard packages, resolved versions, advisory links and high or critical failures.
- [x] Add [isolated verification runs](../README.md#isolated-runs) and [configurable AppHost ports](../samples/MiniBus.Samples.AppHost/README.md#port-overrides). [Verification](changes/isolate-verification/tasks.md#verification) covers readiness, scoped cleanup, failure and cancellation alongside an active developer stack.
- [x] Automate the [isolated Aspire reference workflow](../samples/MiniBus.Samples.AppHost/README.md#automated-verification). [Verification](changes/verify-aspire-workflow/tasks.md#final-verification) covers readiness, seeded Billing and Inventory effects, bounded polling, sanitized diagnostics and cleanup.
- [x] Produce [machine-readable verification reports](../README.md#verification-reports) with per-suite outcomes, counts, durations and cleanup results. [Verification](changes/verification-reports/tasks.md#verification) covers skipped, excluded, blocked and failed checks and sanitized reasons.
- [x] Share [one verification command](../README.md#verification-command) locally and in CI. [Verification](changes/unify-verification/tasks.md#verification) covers preflight, quick checks, isolated integration, Aspire, release and dependency audits in a full run with live Azure disabled.

#### Verification follow-ups

See [run isolation, summary and cancellation evidence](changes/consolidate-verification-runs/tasks.md#local-verification).

- [x] [Verify and require the integration check](changes/consolidate-verification-runs/tasks.md#hosted-verification) on `main`. The [pull request job](https://github.com/kipurane/MiniBus/actions/runs/49173620773/job/151269937367) passed all required SQL Server, Azurite and emulator cases. [Live Azure tests](../.github/workflows/live-azure-servicebus-tests.yml) remain separate.
- [x] [Report readiness for the selected mode](changes/report-mode-readiness/tasks.md#verification). With the developer stack running, flag shared broker conflicts while evaluating isolated integration and Aspire independently. Keep preflight read-only and report missing prerequisites for isolated runs.
- [x] Give each verification run a distinct report directory or identifier. Run twice with the same output base and fail or cancel the second run early. Verify that no earlier results are attributed to the second run.
- [x] Produce a consolidated machine-readable report for `full`, including `quick` results. Preserve per-stage timings, test counts, exclusions, cleanup outcomes and sanitized failure reasons. Identify stages that never ran after failure or cancellation.
- [x] Exercise [the verification command](../eng/verify.py) with real child processes alongside mocked tests. Verify nonzero exit propagation, cancellation during a running stage, completion of owned cleanup and prevention of later stages.

#### Live Azure Service Bus coverage

At `a760ddf`, the [live Azure run](https://github.com/kipurane/MiniBus/actions/runs/50913025058) passed all 16 tests then in the suite with zero failures or skips. See the [live suite guide](../tests/MiniBus.AzureServiceBus.IntegrationTests/README.md) for automatic PR runs and manual dispatch.

- [x] **Scheduled outbox replay**. [ReplayedScheduledOperation_DeliversOnceWhenDue](../tests/MiniBus.AzureServiceBus.IntegrationTests/LiveOutboxReplayIntegrationTests.cs) verifies two schedules use the same broker ID and only one copy arrives when due.
- [x] **Malformed incoming messages**. [MalformedInputs_DeadLetterWithRedactedDiagnosticsWithoutInvokingHandler](../tests/MiniBus.AzureServiceBus.IntegrationTests/LiveProcessingIntegrationTests.cs) verifies separate dead-letter reasons and redacted diagnostics for invalid JSON and an unknown contract, with no handler invocation.
- [x] **Claim-check round-trip**. [DelayedRetry_PreservesClaimCheckReferenceAndRestoresPayloadOnBothDeliveries](../tests/MiniBus.AzureServiceBus.IntegrationTests/LiveClaimCheckIntegrationTests.cs) verifies the live queue preserves the envelope and reference across delayed retry. Both handler attempts receive the original payload from the in-memory store.

#### Other verification work

- [x] Resolve the [Aspire Dashboard advisory](https://github.com/advisories/GHSA-4g86-54fm-h9h8) in the [sample AppHost](../samples/MiniBus.Samples.AppHost/MiniBus.Samples.AppHost.csproj). [Verification](changes/patch-aspire-dashboard/tasks.md#verification) covers Aspire 13.6.5 on macOS ARM64 and the reference environment on isolated ports.
- [x] [Package SQL schema scripts as non-compiling content](changes/fix-sql-package-schema-content/proposal.md). The [consumer check](../eng/verify-sql-package.py) verifies the archive, restored build actions and fresh consumer builds on SDKs 10 and 11.
- [x] [Run solution restore, build, infrastructure-free tests and the TypeScript/Vite build on pull requests without secrets](../.github/workflows/verify.yml). [Local verification](changes/verify-pull-requests/tasks.md#verification) covers the test selection, locked client build and full Podman command.
- [x] Verify mixed outbox batches in SQL Server. [`Outbox_MixedIdentityBatchDispatchesValidRowsAndCountsDecodeFailures`](../tests/MiniBus.Persistence.Sql.Tests/SqlServerIntegrationTests.cs) verifies failure metadata and claim release for an unknown identity alongside a successful dispatch.
- [x] [Report unavailable emulator workflows as xUnit skips](changes/fix-emulator-test-skips/proposal.md). The [offline adapter check](../eng/test_emulator_skips.py) verifies all emulator skips and required CI rejection. [Local verification](changes/fix-emulator-test-skips/tasks.md#verification) covers selective skips, readiness failure and the running stack.
- [x] [Verify clean and incremental Release packs in CI](../eng/verify-release.py). The [hosted job](https://github.com/kipurane/MiniBus/actions/runs/49092800542/job/151012923781) passed for the installed CLI, generated Function App, packaged assets and locked installs. See [timings and regression checks](changes/verify-release-packages/tasks.md#verification).
- [x] [Run required local integration suites](../eng/test-integration.sh) with Podman readiness checks and [verified SQL Server, Azurite and emulator results](changes/run-local-integration-tests/tasks.md#verification).
- [x] Add an [OpenSpec review checklist](review-checklist.md) for task evidence, coverage checks before completion and archival, and a final human assessment. See [workflow verification](changes/add-review-checklist/tasks.md#verification).

### Core and processing architecture

- [x] Decide whether to introduce a broader `MiniBusOptions` core configuration object beyond the current package-specific options.
- [x] Refactor `MiniBusProcessor` orchestration into explicit pipeline behaviors.
- [x] Add a pipeline context that can carry received message metadata, deserialized payloads, headers, recoverability state, saga state, outgoing operations, and settlement decisions.
- [x] Add unit tests for pipeline ordering and behavior isolation.

### SQL persistence and production reliability

- [x] Create `MiniBus.Persistence.Sql`.
- [x] Add a provider-neutral SQL connection/session abstraction based on caller-provided `DbConnection`.
- [x] Add first-class SQL Server/Azure SQL provider support with `Microsoft.Data.SqlClient`.
- [x] Add connection-string-based registration for SQL Server/Azure SQL while preserving the existing `DbConnection` factory escape hatch.
- [x] Define how MiniBus persistence shares a transaction boundary with business data when configured.
- [x] Implement inbox table schema and duplicate-message detection.
- [x] Complete duplicate messages without re-running business handlers.
- [x] Implement outbox table schema.
- [x] Capture outgoing `Send`, `Publish`, and `Schedule` operations into the outbox.
- [x] Dispatch pending outbox operations after successful processing.
- [x] Add deterministic outgoing message IDs for replay-safe outbox dispatch.
- [x] Mark outbox operations as dispatched and support retry metadata after dispatch failures.
- [x] Harden outbox crash recovery semantics with SQL Server/Azure SQL integration coverage.
- [x] Add cleanup and expiry policy for inbox/outbox records.
- [x] Decide whether migrations are framework-owned or shipped as SQL scripts.
- [x] Add SQL Server/Azure SQL integration tests for schema creation, inbox duplicate detection, outbox capture, outbox replay, transaction behavior, and cleanup.
- [x] Add a high-level SQL outbox dispatch/drain acceptance test that processes the reference workflow, captures SQL outbox rows, runs `SqlMiniBusOutboxDispatcher.DispatchPendingAsync`, and verifies the configured transport receives the expected send, publish, and schedule operations.
- [x] Add opt-in hosted-service SQL outbox dispatch with bounded cycles, startup drain, failure backoff, best-effort wake-up, graceful shutdown behavior, and tests.
- [x] Add timer-triggered Azure Functions SQL outbox dispatcher reference path and sample.

### Saga follow-ups

Basic saga contracts, correlation, invocation, in-memory persistence, SQL persistence, and Service Bus-backed timeout behavior exist.

- [x] Implement SQL saga persistence.
- [x] Implement durable optimistic concurrency using SQL version metadata.
- [x] Ensure saga persistence failures and concurrency conflicts flow through recoverability.
- [x] Add saga timeout scheduling APIs or conventions.
- [x] Decide whether saga timeouts use Service Bus scheduled messages only or an optional SQL timeout table.
- [x] Add integration tests for SQL saga load/create/save/complete and concurrency conflicts.
- [x] Add integration tests for saga timeout dispatch.

### Azure Storage support

- [x] Create `MiniBus.Persistence.AzureStorage` or equivalent storage package.
- [x] Implement Blob payload store.
- [x] Implement large payload claim-check support.
- [x] Add receive-side claim-check resolution before deserialization.
- [x] Implement audit blob writer.
- [x] Add Testcontainers-backed Azurite or live-resource-gated integration tests for Blob payload storage.

### Observability

- [x] Add structured logging integration.
- [x] Add correlation-aware log scopes.
- [x] Add OpenTelemetry-friendly activities/tracing.
- [x] Emit diagnostic metadata such as endpoint name, message type, message id, correlation id, causation id, handler type, retry attempt, delayed retry attempt, saga type, and saga correlation id.
- [x] Add processing outcome diagnostics for completed, retried, delayed, dead-lettered, skipped duplicate, saga-completed, and outbox-dispatched outcomes.
- [x] Add metrics for processing duration, handler duration, retry counts, dead-letter counts, outbox dispatch duration, and saga handling.
- [x] Add tests or verification hooks for log/tracing metadata.

### Developer experience

- [x] [Validate endpoint configuration at startup](changes/validate-endpoints/tasks.md#local-verification). Check serializer, handler and saga registrations, trigger and retry routes, schema version, identity mappings and dispatcher ownership. Offer diagnostics for commands with no consumer while preserving intentional saga-only and ignored-event paths.
- [x] Generate a [Service Bus deployment checklist](../src/MiniBus.Templates/content/MiniBus.AzureFunctions.ServiceBus/README.md#service-bus-deployment-checklist) with the Functions starter. [Verification](changes/document-service-bus-provisioning/tasks.md#local-verification) covers generated routes, access, subscription ownership, drift detection and the Billing and Inventory walkthrough.
- [x] [Scope SQL outbox claims by producing endpoint](../src/MiniBus.Persistence.Sql/README.md#sharing-an-outbox-across-endpoints). [SQL Server verification](changes/filter-outbox-by-endpoint/tasks.md#local-verification) covers two endpoints with different routes in a shared schema, retries, expired leases and table-wide compatibility.
- [x] Add a [processor test harness](../src/MiniBus.AzureFunctions.Testing/README.md) with a controllable clock, recording transport and settlement, duplicate delivery, fault injection and ordered saga scenarios. [Verification](changes/processor-harness/tasks.md#verification) exercises the Functions processor, sender and message actions.
- [x] [Verify earlier JSON contracts, queued aliases, stored outbox rows and saga data](changes/verify-contract-compatibility/tasks.md#verification). See [rollout, rollback and payload migration](../README.md#upgrading-a-contract) when an alias alone is insufficient.

- [x] Add source generator for Azure Function wrappers.
- [x] Add Roslyn analyzers for common configuration and handler mistakes.
- [x] Add project templates.
- [x] Add package metadata and central build props before real NuGet publishing.
- [x] Add a buildable Azure Functions billing sample project that demonstrates MiniBus registration, handler code, Service Bus routing, recoverability, and saga setup.
- [x] Expand the billing sample into a fuller locally runnable reference app against the Azure Service Bus emulator once the remaining core production features are stable.
- [x] Add an inventory or multi-endpoint sample on top of the emulator-backed reference workflow.
- [x] Add the timer-triggered SQL outbox dispatcher sample.
- [x] Add live Azure Service Bus integration tests once the emulator-backed sample workflow is stable and reusable Azure infrastructure exists.
- [x] Add documentation for configuration, routing, recoverability, sagas, SQL persistence, outbox behavior, observability, and testing.
- [x] Add a `MiniBus.Testing` package with `TestableMiniBusContext`, fake bus helpers, and handler test harnesses.

### Tooling and local operations

The completed local tooling provides the foundation for [production tooling](#production-tooling).

- [x] Create a tooling proposal that defines the shared tooling substrate, package/project boundaries, provider model, and first safe operations.
- [x] Add a provider-neutral tooling core for read models and action contracts over inbox, outbox, sagas, broker state, and observability sources.
- [x] Add SQL tooling readers for inbox, outbox, and saga state, including filtering by endpoint, message id, correlation id, status, and time window.
- [x] Add safe SQL outbox operations for bounded drain and retry-oriented troubleshooting over the existing `SqlMiniBusOutboxDispatcher`.
- [x] Add CLI inventory and bounded DLQ metadata peek in the [open inspection change](changes/add-service-bus-inspection/proposal.md).
- [x] [Verify broker diagnostics through the public CLI](changes/harden-broker-diagnostics/tasks.md#verification). Cover broker-only and missing settings, absent counts versus reported zero, wrapped SDK errors and correlation/type fallbacks. Keep peek output bounded, asynchronous and metadata-only.
- [x] [Prevent stale responses in the web client and use the full inbox key](changes/keep-tooling-results-current/tasks.md#verification). Test rapid view changes, competing timeline queries and identical message IDs at two endpoints.
- [x] [Peek at one dead-letter queue beside a SQL timeline](changes/inspect-dead-letters-in-browser/tasks.md#verification). Compare exact correlation matches in a bounded, read-only metadata sample from a queue or subscription.
- [x] Add a CLI console app over the shared tooling core for local troubleshooting, scripts, and CI diagnostics.
- [x] Add `MiniBus.Tooling.Web` as a packaged ASP.NET Core Minimal API over the shared tooling core so the UI and future remote tooling use a stable HTTP boundary.
- [x] Add a React and TypeScript UI served by `MiniBus.Tooling.Web`, focused first on read-only correlated message timelines, inbox/outbox state, saga state, and list/detail troubleshooting views.
- [x] Add Aspire-based local orchestration for the reference samples, SQL Server, Service Bus emulator, dispatcher host, and `MiniBus.Tooling.Web`.
- [x] Document local-only versus Azure-hosted tooling deployment guidance, including credential handling, read/write action safety, and redaction expectations.

### Production reliability

These are the highest priority fixes from the [review findings](../docs/architecture-review.md#original-findings-from-12-december-2026).

- [x] [Isolate new outgoing messages from retry copies](changes/isolate-outgoing-message-metadata/proposal.md). [Round-trip tests](../tests/MiniBus.AcceptanceTests/OutgoingMessageMetadataTests.cs) cover direct delivery, SQL replay and retry metadata when a handler fails after sending a message.
- [x] [Keep settlement failures out of processing retries](changes/separate-processing-from-settlement/proposal.md). [Verification](changes/separate-processing-from-settlement/tasks.md#verification) covers timeout and lock loss, independent audit and settlement telemetry, and manual settlement in generated wrappers, the template and running sample hosts.
- [x] [Give delayed retries stable per-attempt transport IDs and endpoint-specific destinations](changes/isolate-delayed-retries/proposal.md). [Verification](changes/isolate-delayed-retries/tasks.md#verification) covers original inbox identity in SQL Server, duplicate detection and two subscriptions with only one failing in the Service Bus emulator. Live Azure checks remain opt-in.
- [x] [Create and dispose an async DI scope per processing attempt](changes/scope-processing-attempts/proposal.md). [Validated DI tests](changes/scope-processing-attempts/tasks.md#verification) cover overlapping deliveries, immediate retries, saga and audit sharing, cancellation and cleanup failures.
- [x] [Protect concurrent saga invocation and in-memory state](changes/protect-concurrent-saga-access/proposal.md). [Regression tests](changes/protect-concurrent-saga-access/tasks.md#verification) cover simultaneous first use, overlapping starts, stale saves and competing completion.
- [x] [Prevent failed rows from monopolizing SQL claims](changes/bound-sql-outbox-retries/proposal.md). [SQL Server tests](changes/bound-sql-outbox-retries/tasks.md#verification) verify per-row backoff, attempt limits, quarantine and progress after a full batch fails at sizes one and three.
- [x] [Protect SQL dispatch status updates with a claim token](changes/protect-sql-outbox-claims/proposal.md). [SQL Server tests and timings](changes/protect-sql-outbox-claims/tasks.md#verification) cover overlapping workers, late success, transport and decode failures, and lease sizing without automatic renewal.
- [x] [Define supported inbox and outbox switches](changes/define-persistence-modes/proposal.md). [SQL Server tests](changes/define-persistence-modes/tasks.md#verification) cover all four combinations, duplicate processing, direct sends, caller-owned commit and rollback, and rejection of outbox-only configuration before handling.
- [x] [Classify permanent failures and bound retries during dependency outages](changes/harden-processing-recovery/proposal.md). [Verification](changes/harden-processing-recovery/tasks.md#verification) covers audited rejection of unknown identities, invalid counters and malformed claim-check metadata, duplicate completion, shared retry limits, sensitive header isolation and diagnostic redaction.

### Features for application integration

- [x] Enlist [handler SQL commands](../src/MiniBus.Persistence.Sql/README.md#handler-sql-commands) in the active MiniBus transaction. [SQL Server verification](changes/enlist-handler-sql/tasks.md#verification) covers atomic rollback of business state, saga data, inbox and outgoing operations, retries and caller ownership.
- [x] Enqueue [transactional outgoing operations from HTTP requests or workers](../src/MiniBus.Persistence.Sql/README.md#http-requests-and-workers) without an inbound delivery. [SQL Server verification](changes/transactional-sql-producer/tasks.md#verification) covers application-owned commit, rollback and retry after ambiguous dispatch.
- [x] Add an [opt-in missing-saga policy](../src/MiniBus.AzureFunctions/README.md#events-that-arrive-before-the-saga-starts) for early follow-up events. [Verification](changes/retry-missing-sagas/tasks.md#verification) covers bounded redelivery, completed sagas and late timeouts.

### Throughput and operations

Use the [local timing method and workload matrix](../docs/architecture-review.md#bottlenecks-and-how-to-measure-them) to establish a baseline before changing defaults. [Production tooling](#production-tooling) items 5 and 7 cover cleanup and query performance.

- [x] [Benchmark direct and durable delivery](../docs/delivery-benchmark.md) under steady load, bursts and dependency failures. [Verification](changes/benchmark-delivery/tasks.md#verification). Record p50/p95/p99 end-to-end latency, throughput, allocations, pool waits, lock loss, backlog recovery time and duplicate effects across host concurrency and saga key distributions.

#### Azure scaling roadmap

Use the [Azure scaling guide](../docs/scaling-on-azure.md). Track the benchmark and hosting guidance under [production deployment priorities](#production-deployment-priorities). Keep local benchmark results separate from hosted measurements.

##### P0 — Establish capacity and correctness

- **1. Benchmark end-to-end delivery on Azure Functions** (deployment item 2). Verify cold starts, steady traffic, bursts and dependency failures on isolated Azure resources. Report simulated sender faults separately from service outages. Compare direct and durable delivery through downstream settlement. Record plan, instance count, concurrency, payload size, key distribution, p50/p95/p99 latency, useful throughput, backlog drain time and cost. Measure transaction duration and pool waits with slow handlers, Blob reads and writes and large outgoing batches. Profile serialization, header copies, handler reflection and Blob container checks before optimizing. Document opt-in, limits and cleanup.
- [x] **2. Test multi-instance correctness** [Local verification](changes/test-multi-instance-delivery/tasks.md#verification) (`test-multi-instance-delivery`). Prove overlap across separate workers sharing SQL and Service Bus. Race duplicate IDs, concurrent saga starts and updates, dispatcher claims and lease expiry. Interrupt workers before and after commit and after send. Reconcile inbox keys, business effects, saga versions, replay IDs and settlements after recovery.
- **3. Validate production hosting guidance** (deployment item 4). [Sample checks](changes/validate-hosting-guidance/tasks.md#verification) cover configuration and rejection of process-local saga state in hosted Billing. Use the hosted trials to establish operating limits.

##### P1 — Improve delivery under load

- [x] **4. Increase SQL outbox throughput** [Local verification](changes/scale-sql-outbox-dispatch/tasks.md#verification) (`scale-sql-outbox-dispatch`). Compare sequential dispatch with bounded concurrency, grouped sends, batched SQL writes and multiple claim owners. Preserve per-row outcomes, scheduling, cancellation and deterministic replay. Verify lease headroom and the timer's ability to catch up.
- [x] **5. Support Service Bus sessions** [Verification](changes/support-service-bus-sessions/tasks.md#verification) (`support-service-bus-sessions`). Carry business keys across sends, publishes, outbox, retries, timeouts and replay. Cover manual and generated triggers, session-enabled topology, same-key serialization, independent keys, lock loss and ordering limits.
- [x] **6. Detect downstream saturation** [Verification](changes/observe-scaling-pressure/tasks.md#verification) (`observe-scaling-pressure`). Correlate existing dispatcher health with arrival and settlement rates, host concurrency, SQL waits, throttling, lock loss and saga conflicts. Exercise backpressure during an outage and verify alerts and recovery as load falls.

##### P2 — Optimize specialized workloads

- [x] **7. Evaluate batch receiving** [Verification](changes/evaluate-batch-receiving/tasks.md#verification) (`evaluate-batch-receiving`). Compare independent messages with single delivery. Verify per-message scopes, lock budgets, partial failures, retries and settlement before recommending batch sizes.
- [x] **8. Evaluate streaming payloads** [Measurements](../docs/scaling-on-azure.md#streaming-payload-experiment) and [verification](changes/evaluate-streaming-payloads/tasks.md#verification) (`evaluate-streaming-payloads`). Compare peak memory and latency with buffered Blob claim-check under concurrency. Exercise cancellation, retry, retention and stream disposal.

#### Audit performance

Ranked by expected impact on delivery latency, throughput and stored bytes. In the [local 64 KiB trial](../docs/auditing.md#local-delivery-measurements), enabling Blob writes added about 11 ms to median delivery time. Both capture modes made two storage requests per record. Measure the contribution of each request before projecting Azure savings.

- [ ] **P1 · AUD-01 · Reduce time waiting for Blob storage.** Measure writer duration and envelope bytes with bounded metric dimensions. Compare per-write container creation checks with one-time provisioning under concurrent startup, container deletion and storage outages. Report requests per record, p95/p99 through settlement, useful deliveries/s and lock losses. Preserve failure propagation and block settlement when a required write fails.
- [ ] **P1 · AUD-02 · Make metadata-only capture easy to select.** The local trial used 926 bytes per record versus 88,348 with inline capture. Lead with the processor settings, deprecate ineffective storage capture options and preserve existing defaults. Test stored JSON through public registration for inline and claim-checked bodies. Compare allocations and bytes uploaded per record.
- [ ] **P2 · AUD-03 · Correlate audit decisions with settlement.** Add the audit ID to terminal logs and traces. Keep IDs out of metric tags and avoid an extra storage request. Verify distinct records across timeout and redelivery, preserve unknown broker outcomes and measure added telemetry volume.

Keep [AUD-04](#deferred-tooling) deferred until a specific query or durability requirement justifies additional writes.

#### Core performance

See the [Core performance review](../docs/performance-review.md#serialization-before-and-after) for benchmark results, regression tests and reproduction steps.

- [x] **Reduce inline audit allocations** (`stream-audit-envelope-json`). Encode body memory directly as Base64 in UTF-8 JSON. At 256 KiB, allocated bytes fell 91.5% and encoding time fell 89.0%.
- [x] **Serialize messages directly to UTF-8** (`serialize-messages-to-utf8`). Preserve the declared type and configured JSON options. At 64 KiB, allocated bytes fell 67.9% and serialization time fell 55.3%.
- [x] **Reuse saga lookup results** ([verification](changes/cache-saga-fallback-lookups/tasks.md#verification)). Cache up to 64 fallback types per registration snapshot. [Benchmarks](../docs/performance-review.md#saga-lookup-before-and-after) show zero allocation for warm derived matches and misses at 1, 16 and 64 mappings.

---

## Deferred feature backlog

This list captures capabilities that may become valuable later but should not distract from the active framework baseline. Promote an item into the remaining feature backlog only when there is a clear use case, an OpenSpec proposal, and a reason to implement it in the next planning horizon.

- [ ] Add a SQL-managed scheduled-message store and dispatcher if MiniBus needs transport-independent delayed delivery, timeout cancellation/replacement, or operational inspection beyond Azure Service Bus scheduled messages.
- [ ] Add request/reply if a workflow needs typed responses. Define correlation, deadlines, fault replies, late responses and outbox behavior first.
- [ ] Add optional Azure Table Storage inbox and saga persistence if MiniBus needs a SQL-free Azure Storage reliability mode for lightweight/serverless workloads.
- [ ] Add an optional one-topic-per-event-type topology if the shared topic plus subscription filter model becomes too limiting.

### Interactive showcase follow-ups

Extend the [interactive showcase](changes/add-interactive-showcase/proposal.md) after the initial walkthrough. For each scenario, show the business outcome first and let developers inspect the supporting evidence for the same order.

- [ ] **Pause and resume the outbox dispatcher.** Place an order while dispatch is paused. Show the committed Billing work and pending SQL outbox operations, then resume dispatch and watch Inventory reserve the item without resubmitting the order.
- [ ] **Deliver the same order twice.** Deliver the same logical message to Billing twice. Show the inbox suppressing the second delivery and verify that invoice, receipt command and reservation counts stay unchanged.
- [ ] **Recover during automatic retries.** Make Inventory fail a fixed number of attempts and recover before retries run out. Show one reservation, no dead letter and no operator intervention.
- [ ] **Restart services mid-order.** Restart the sample hosts after Billing commits and before dispatch. Show the same order resuming from persisted state with one reservation and no repeat Billing work.
- [ ] **Investigate several failed reservations.** Allow multiple outstanding orders, group their dead letters by failure reason and recover only the previewed queue head. Show which orders still need attention. Demonstrate bounded group recovery once [UI-25 and UI-26](#visual-operations-and-system-understanding) are in place.

### Deferred tooling

- [ ] Revisit a full Service Bus Explorer replacement only if [UI-20](#visual-operations-and-system-understanding) leaves concrete operator needs unmet.
- [ ] Add direct Azure Monitor or Application Insights queries if local diagnostics and [UI-22](#visual-operations-and-system-understanding) links prove insufficient.
- [ ] **P3 · AUD-04 · Evaluate durable audit history for demonstrated gaps.** If SQL state, logs and traces cannot answer timeline queries, compare an asynchronous endpoint-scoped Blob metadata index with a dedicated store. Measure query latency, indexing lag, retention and write volume. If committed business changes require complete evidence, evaluate an enlisted SQL audit row with later export. Measure transaction time, throughput and export backlog, and verify recovery after an upload outage. See [audit recommendations](../docs/auditing.md#recommended-improvements).
- [ ] Add remote Azure Container Apps or Container Apps Environment deployment templates for the tooling API/UI if local tooling proves useful enough.
- [ ] Evaluate historical replay after single-message recovery is proven. Apply the [production recovery safeguards](#production-tooling) to each operation. Keep unrestricted bulk replay out of scope.
- [ ] Defer general-purpose message composition, sending and arbitrary body editing until a specific operator workflow justifies write access.
- [ ] Revisit graphical saga design and manual state changes only if read-only saga diagnostics reveal a concrete need. Treat state changes as recovery actions.
- [ ] Consider custom log aggregation or dedicated hosted monitoring infrastructure only if existing telemetry backends and dashboards cannot meet operational needs.
