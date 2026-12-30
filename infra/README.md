# Deploy MiniBus on public Azure

This reference creates a [Flex Consumption](https://learn.microsoft.com/azure/azure-functions/functions-infrastructure-as-code) deployment for the Billing worker and timer, or a separate HostedDelivery receiver. It provisions infrastructure only. Publish code after applying SQL and granting access. Live deployment and deletion still need verification.

## Choose a target

Use Azure CLI with deployment stacks, Bicep (tested with 0.50.24), Functions Core Tools v4, .NET 10 and an Entra SQL client. Select a region supporting .NET 10 isolated Flex, register Microsoft.App for subnet delegation and check regional quota. The deployer needs stack, resource and role assignment write/delete permissions in a **fresh dedicated group**. Keep the Entra admin group, operator identities, driver, billing alerts and all shared resources outside it. Never reuse names or attach shared children to a managed parent. Reserve the group for one stack, one profile and one writer.

Set SUB to the subscription GUID, RG to a new group name, REGION to the Azure region, ADMIN to an existing Entra group display name and ADMIN_ID to its object ID. Use Bash from the repository root. Choose one profile. For benchmark runs obtain approval for the USD ceiling and hours (1–24) before creating resources. Set a Cost Management alert and an independent timer **before** deployment. Include startup and cleanup in both limits. Stop early enough to remove resources before either limit, including on failure. Cost data lags. The template requires and reports these limits, it cannot stop charges. Do not start if projected spend including margin exceeds the budget. Never reset the deadline on redeploy.

```bash
set -eu
az account set --subscription "$SUB"
profile='{"kind":"billing"}'
# For a separate disposable run instead, supply approved values, for example
# profile='{"kind":"benchmark","budgetUsd":10,"hours":2}'
# Save this timestamp with the run record. Restore it in a new shell before retrying.
: "${STARTED_UTC:=$(date -u +%Y-%m-%dT%H:%M:%SZ)}"
printf 'Original start UTC %s\n' "$STARTED_UTC"
az group create -n "$RG" -l "$REGION" -o none
params=("startedUtc=$STARTED_UTC" "adminGroup=$ADMIN" "adminId=$ADMIN_ID" "workload=$profile")
az deployment group what-if -g "$RG" -f infra/main.bicep -p "${params[@]}" --result-format ResourceIdOnly
```

Review the plan for creates only. Abort on collisions. The virtual network uses 10.35.0.0/16 with a dedicated Functions subnet and SQL service endpoint. Each app has a 2 GB Flex plan capped at 40 instances, its own host and package account and a system identity. Standard Service Bus, S0 SQL and workspace-based Application Insights incur charges even between tests.

```bash
az stack group create -g "$RG" -n minibus --template-file infra/main.bicep \
  --parameters "${params[@]}" --action-on-unmanage detachAll --deny-settings-mode none -o none
az stack group show -g "$RG" -n minibus --query outputs
snapshot=$(mktemp)
az stack group show -g "$RG" -n minibus --query '{id:id,resources:resources[].{id:id}}' -o json > "$snapshot"
cat "$snapshot"
```

Review and retain that inventory in a protected location outside the repository. Record the prefix, app names, principal IDs and benchmark stopUtc. Check that the stack owns only the expected new resources. If deployment fails inspect stack state, failed operations and any untracked resources immediately.

## Initialize SQL

As the Entra administrator, allow only the operator's current public IP temporarily through the SQL firewall. Connect to `<prefix>.database.windows.net` with encryption and Entra authentication. Select MiniBus for Billing or MiniBusBenchmark for HostedDelivery. Run each [schema file](../src/MiniBus.Persistence.Sql/Schema) in ascending filename order from 001 through 006, stopping on error. For the benchmark also run [receipts.sql](../eng/HostedDelivery/receipts.sql) once. Remove temporary firewall access after setup. Allow the driver's specific address for the duration of a benchmark.

Create contained users from Entra in that database, substituting actual app names and verifying object IDs. For Billing run

```sql
CREATE USER [<prefix>-worker] FROM EXTERNAL PROVIDER;
CREATE USER [<prefix>-dispatcher] FROM EXTERNAL PROVIDER;
GRANT SELECT, INSERT ON MiniBus.Inbox TO [<prefix>-worker];
GRANT SELECT, INSERT ON MiniBus.Outbox TO [<prefix>-worker];
GRANT SELECT, INSERT, UPDATE ON MiniBus.Sagas TO [<prefix>-worker];
GRANT SELECT, UPDATE ON MiniBus.Outbox TO [<prefix>-dispatcher];
```

For HostedDelivery use a dedicated Entra driver identity and run

```sql
CREATE USER [<prefix>-receiver] FROM EXTERNAL PROVIDER;
CREATE USER [<driver>] FROM EXTERNAL PROVIDER;
GRANT SELECT, INSERT ON MiniBus.Inbox TO [<prefix>-receiver];
GRANT SELECT, INSERT, UPDATE ON MiniBus.Sagas TO [<prefix>-receiver];
GRANT INSERT ON dbo.BenchmarkReceipts TO [<prefix>-receiver];
GRANT SELECT, INSERT ON MiniBus.Inbox TO [<driver>];
GRANT SELECT, INSERT, UPDATE ON MiniBus.Outbox TO [<driver>];
GRANT SELECT ON MiniBus.Sagas TO [<driver>];
GRANT SELECT ON dbo.BenchmarkReceipts TO [<driver>];
```

## Publish and check

Wait for RBAC propagation. From each project directory run `func azure functionapp publish <app-name> --dotnet-isolated`. Publish [Billing](../samples/MiniBus.Samples.Billing.FunctionApp) to worker and [its timer](../samples/MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp) to dispatcher. Check that the worker lists only the generated [BillingInput, BillingEvents and BillingTimeouts](../samples/MiniBus.Samples.Billing.FunctionApp/BillingTriggers.cs) functions and the dispatcher lists only BillingOutboxDispatcher. Both use BillingSqlEnabled and the same managed identity BillingSql connection. Leave ServiceBus unset so ServiceBus__fullyQualifiedNamespace selects managed identity. For [accurate trigger scaling](https://learn.microsoft.com/azure/azure-functions/functions-bindings-service-bus-trigger), the worker has Service Bus Data Owner only on its three trigger entities. This includes management rights. The worker receives billing-queue, billing-timeouts and domain-events/billing and can schedule retries to both queues. The timer drains every ten seconds and sends to the topic and four queues. Receipt and inventory destinations retain messages for separate consumers. The private minibus-payloads container is reserved for claim-check, with worker Blob Data Contributor access. Billing does not enable offloading by default.

Follow the [doctor settings](../src/MiniBus.Tooling.Cli/README.md#deployment-doctor) with separate operator credentials in the environment. Export the actual retry and retention policy, one Billing dispatcher, queues billing-queue, billing-timeouts, billing-receipts and inventory-queue, and subscription domain-events/billing with `"sqlRules":{"$Default":"sys.Label = 'billing.invoice-created'"}`. Keep claim-check off in the export until enabled. Use a short-lived namespace Manage policy for inspection only, then revoke it. Run `minibus doctor --format json --schema MiniBus`. Resolve failures (1) and incomplete evidence (2). Verify container access separately with the worker identity. Send one controlled CreateInvoice with a queue Send credential. Check Application Insights for the command and event triggers, retry errors and timer progress, confirm SQL dispatch and refresh processing evidence within five minutes. Require exit 0 before opening normal traffic.

For the benchmark publish only [HostedDelivery](../eng/HostedDelivery) to receiver. The app resolves the dedicated namespace Receiver policy (Manage, Listen and Send for trigger scaling) and isolated host storage key inside ARM because the benchmark parses connection strings. Protect app settings and disable debug logging of deployment requests. Supply the separate queue Send connection to the driver via protected BenchmarkBus, plus BenchmarkSql with Entra driver authentication, BenchmarkQueue=minibus-benchmark and BenchmarkConsent=isolated. Run the [Flex cases](../docs/hosted-delivery.md) within the recorded limits. Check receipts and instance counts.

## Remove only owned resources

Stop publishers and consumers, drain or retain required evidence and confirm data loss is acceptable. Freeze changes. Compare the saved inventory with the original plan and inspect children and data for shared use. Deleting a parent also removes its children. Never take a new snapshot merely to bypass a mismatch. Record IDs and health of shared controls outside the stack before removal.

```bash
python3 infra/cleanup.py "$SUB" "$RG" "$snapshot"
az resource list --subscription "$SUB" -g "$RG" --query '[].id'
```

The helper requires your explicit confirmation of exclusive ownership because the stack inventory cannot reveal unmanaged children or shared data. It checks the stack ID and exact managed inventory and asks Azure CLI to confirm stack deletion with deleteResources. It leaves the group intact. On drift, failed creation or partial removal reconcile individual IDs and ownership manually. Verify all owned resources are gone, shared controls remain accessible, and reconcile final costs. Remove temporary credentials, firewall exceptions and alerts. Retain the empty group until separately reviewed.

Run `python3 infra/test_stack.py` with bicep on PATH for offline compilation, parameter checks and simulated cleanup.
