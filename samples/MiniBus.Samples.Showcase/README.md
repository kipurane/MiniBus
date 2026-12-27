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

The showcase allows one unresolved order at a time and lists the latest 20 orders. Use Ctrl+C in the launcher and wait for the stopped message. Run the command again for a clean session.

## If an order stays in Processing

The showcase saves the order before sending the Billing command. A timeout can leave the send outcome unknown. Keep the session open, select the latest order and check **Technical details**. Use its correlation ID in Tooling to look for the Billing inbox record and outgoing operations. A pending inbox entry in the showcase does not prove that the broker rejected the command.

Do not submit a duplicate. If Billing never receives the command, the unresolved order blocks the next order. The showcase has no in-session resend action. Save any evidence you need, stop the launcher with Ctrl+C and start a fresh disposable session. This discards the session database and broker.

## If recovery is interrupted

Keep the session running while investigating. A missing acknowledgement or missing settlement evidence requires reconciliation. Never repeat a send based on an empty queue alone. Compare Inventory attempts and reservations with the [provider journal](../../src/MiniBus.Tooling.AzureServiceBus/README.md#reconcile-interrupted-recovery). The journal is in the presenter file's private temporary directory and remains after shutdown when entries exist. Preserve it before the OS removes temporary files. Stopping destroys the session broker and database. Do not clear the journal to force a retry.

## Verify the browser workflow

With Google Chrome installed, run the following from the repository root after accepting the same license terms. The check drives Chrome through both orders and recovery, then verifies shutdown. In a fresh session it exercises duplicate reservations and restarts the presenter over simulated recovery journal entries. A final launch tests cancellation during startup.

```bash
driver=$(mktemp -d)
npm install --prefix "$driver" --ignore-scripts playwright-core@1.58.2
ACCEPT_EULA=Y NODE_PATH="$driver/node_modules" python3 eng/verify_showcase.py
```

Set `SHOWCASE_SCREENSHOTS` to an existing directory to capture the three views.
