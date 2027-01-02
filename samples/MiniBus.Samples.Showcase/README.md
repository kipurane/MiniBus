# Show MiniBus in five minutes

Use a local development machine with [the Aspire prerequisites](../MiniBus.Samples.AppHost/README.md#prerequisites), Python 3.8+, Node.js and npm for the tooling build. Allow several minutes for startup before presenting. No Azure account is needed.

From the repository root, if you accept the SQL Server and Service Bus emulator license terms, run

```bash
ACCEPT_EULA=Y ./eng/showcase.sh
```

The launcher builds the samples, reserves separate ports and starts temporary SQL Server, Azurite and Service Bus resources. It waits up to four minutes after launch for the Functions, schema, tooling reads, broker and showcase. If a probe times out, check the last waiting line and run `python3 eng/verify.py preflight` to check the isolated Aspire prerequisites.

Open the printed loopback address. In a separate terminal, use `cat` with the printed presenter file path and paste its contents into the access form before sharing your screen. The one-time code disappears from disk on login. Keep that browser session open. Use a trusted local machine and synthetic data only. The sample uses the session database administrator for setup and writes. Keep the environment private.

## Presenter script

1. **First minute — Place an order.** Wait for Reserved. Point to one invoice, one receipt command dispatched and one reservation. Dispatch tells us the broker accepted the command. Customer delivery and payment are outside this demo.
2. **Second minute — Follow the message.** Expand Technical details. Show the incoming message, the outgoing operations and the saga awaiting payment. Copy the correlation ID to inspect the timeline in read-only MiniBus Tooling.
3. **Third minute — Interrupt Inventory.** Choose Simulate inventory outage, then Place order. Wait for Dead-lettered. Billing finished its work. Show the initial failure and three immediate retries. Reload to demonstrate that the history survives.
4. **Fourth minute — Recover one reservation.** Choose Restore Inventory. The dead letter stays put. Preview recovery, check the delivery number and inventory-queue destination, enter a non-sensitive reason such as “Stock service restored” and confirm within five minutes.
5. **Last minute — Show the result.** Wait for Recovered. Compare the counts with the failed view. Only the reservation changed. Point out the acknowledged send, removal of the dead letter and retained attempt history. Select the first order to show it was unaffected.

At steps 3 and 5, expand Technical details and choose **Download journey with IDs**. Open MiniBus Tooling, submit the selected correlation ID with **Timeline** and choose the file under [Message journey](../../src/MiniBus.Tooling.Web/README.md#message-journeys). Compare four failed attempts with the replay and one confirmed reservation. Billing stays at one invoice and one receipt dispatch. Delete both sensitive files after use.

The showcase allows one unresolved order at a time and lists the latest 20 orders. Use Ctrl+C in the launcher and wait for the stopped message. Run the command again for a clean session.

## If an order stays in Processing

Placement commits the order and a CreateInvoice command together in SQL. The Billing dispatcher polls the Showcase producer outbox every five seconds in this session. Keep the launcher running. If the Inventory queue check fails, the page still shows SQL evidence and pauses actions until the queue is reachable. If the presenter process restarts, sign in with the new code and select the latest order. Stopping the launcher discards the database and broker.

Check **Submission** in Technical details and look up the message ID in Tooling.

- **Queued** means the order is saved and dispatch is unconfirmed. Check the dispatcher and emulator. An interrupted claim can take five minutes to expire.
- **Retry pending** means the dispatcher will retry automatically. Restore connectivity and wait. Even if the broker accepted the first send, the retry uses the same ID and Billing's inbox suppresses duplicate processing.
- **Acknowledged** confirms dispatch. The separate inbox and business counts show what Billing and Inventory actually processed. Once the reservation completes, continue with the next order.
- **Quarantined** means automatic retries stopped. Fix the cause and have an authorized operator [recover the original row](../../docs/recover-outbox.md) after checking Billing evidence.
- **Unknown** means the submission row is missing. Reconcile the inbox and outgoing operations before continuing.

Never place a replacement order to retry an uncertain send. If placement itself times out, refresh and check the latest order first. A rolled-back transaction leaves neither an order nor a command.

## If recovery is interrupted

The presenter reads recovery status through the authorized tooling provider. It checks the queue head before showing settlement and requires a matching Inventory reservation before showing recovery. Keep the session running while investigating. A missing acknowledgement or missing settlement evidence requires reconciliation. Never repeat a send based on an empty queue alone. Compare Inventory attempts and reservations with the [provider journal](../../src/MiniBus.Tooling.AzureServiceBus/README.md#reconcile-interrupted-recovery). The journal is in the presenter file's private temporary directory and remains after shutdown when entries exist. Preserve it before the OS removes temporary files. Stopping destroys the session broker and database. Do not clear the journal to force a retry.

## Verify the browser workflow

With Google Chrome installed, run the following from the repository root after accepting the same license terms. The check drives Chrome through both orders and recovery, then verifies shutdown. The browser also simulates a missing placement response and displays a retry with confirmed Billing evidence. In a fresh session the test forces a rollback, interrupts acknowledgement recording after a real send, verifies replay and continued ordering, checks duplicate reservations and restarts the presenter over simulated tooling status. A final launch tests cancellation during startup.

```bash
driver=$(mktemp -d)
npm install --prefix "$driver" --ignore-scripts playwright-core@1.58.2
ACCEPT_EULA=Y NODE_PATH="$driver/node_modules" python3 eng/verify_showcase.py
```

Set `SHOWCASE_SCREENSHOTS` to an existing directory to capture the four views.
