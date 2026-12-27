# Interactive MiniBus showcase

## Why

Prospective users can run the Billing sample, but following one order through a failure and recovery requires piecing together several tools. A presenter should be able to show which work survived an outage and let developers inspect the evidence behind each outcome.

## What Changes

- Launch an isolated local showcase with one command and a browser URL. Include a five-minute presenter guide for a warmed-up environment.
- Place a sample order and watch Billing create an invoice, dispatch a receipt command and request an Inventory reservation. Let the audience expand the same order to see message identities, retries, SQL records and saga state.
- Simulate an Inventory outage for a second order. Show Billing's successful work alongside the failed reservation as MiniBus exhausts retries and dead-letters the command.
- Restore Inventory, preview and confirm recovery of that one delivery, then show the reservation and unchanged Billing results side by side.
- Verify both paths against the local emulator and support repeat presentations without clearing shared resources.

## Capabilities

### New Capabilities

- `interactive-showcase` covers the local presentation session, live order views, controlled failure and verified single-message recovery.

### Modified Capabilities

None. The showcase consumes the host action from `resubmit-dead-letter-messages`. Tooling Web and CLI inspection stay read-only.

## Impact

Adds an opt-in sample web host, Aspire wiring, sample persistence and diagnostics, launcher, tests and presenter documentation. The Service Bus tooling provider needs a supported way to use the local emulator's separate messaging and management ports. Existing sample defaults and production processing policies stay unchanged. No live Azure resources are required.
