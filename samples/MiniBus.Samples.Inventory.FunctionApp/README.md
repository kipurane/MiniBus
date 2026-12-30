# MiniBus.Samples.Inventory.FunctionApp

For optional local failure and retry counts, [enable processing health export](../../src/MiniBus.Tooling.Cli/README.md#export-from-the-local-sample-workers) before starting both workers.

This sample is the Inventory endpoint for the emulator-backed Billing reference workflow. It owns `inventory-queue`, processes `ReserveInventory`, and keeps its handler code independent from Azure SDK trigger types.

Build it without local infrastructure:

```bash
dotnet build samples/MiniBus.Samples.Inventory.FunctionApp/MiniBus.Samples.Inventory.FunctionApp.csproj
```

Run it after the Billing sample emulator stack is ready:

```bash
./samples/MiniBus.Samples.Inventory.FunctionApp/run-local.sh
```

The script starts Azure Functions Core Tools on port `7072` by default so it can run beside the Billing Function App. Set `MINIBUS_INVENTORY_FUNCTIONS_PORT` when another port is needed.

Seed the workflow through the Billing sample:

```bash
./samples/MiniBus.Samples.Billing.FunctionApp/seed-local.sh
```

Inventory should log that `ReserveInventoryHandler` reserved the sample SKU for the seeded invoice.

## Durable reservations

By default the in-memory log appends every delivery and resets on restart. For the one-reservation-per-invoice trial, stop the workers and start with fresh invoice IDs.

1. Run [InventoryReservations.sql](InventoryReservations.sql) once in an Inventory-owned SQL Server or Azure SQL database. Grant the worker SELECT and INSERT on the table. For a different existing schema, replace `[dbo]` in the script and set `InventoryReservationsSchema` to the unquoted name.
2. Set `InventoryReservationsSql` through a private environment variable or Function App setting on every Inventory worker using the same database and schema. Leave it unset for showcase sessions, which have a separate outage and recovery store.
3. Start Inventory and seed Billing as above. Compare `SELECT InvoiceId, CustomerId, Sku, Quantity FROM dbo.InventoryReservations` with the submitted invoices after drain and replay. Use exact comparisons including case and trailing spaces. Each string must be nonblank and fit 200 UTF-16 code units.

The SQL row is the reservation. It commits before message completion. Repeated commands with matching details complete without another insert or reservation log, even with a different message ID. A changed customer, SKU or quantity leaves the original intact and follows the three immediate retries and dead-letter policy. Inspect conflicts before replay. Database errors also enter recoverability. Keep rows for as long as replay is possible.

To return to the lightweight sample, drain and stop all workers before removing the settings. Local mode has no access to prior SQL reservations.
