# Service Bus provisioning guidance

## Why

[Endpoint validation](../../../src/MiniBus.AzureFunctions/README.md#validate-endpoint-configuration-at-startup) checks declarations locally. A valid host can still point at a missing subscription or a retry queue that another endpoint consumes.

## What Changes

- Keep Azure resource creation in the application's deployment process. Generate a deployment checklist with the Functions starter that maps each route to its entity, owner and required access.
- Show how to extend the checklist for Billing and Inventory, including subscription filters, scheduled delivery and endpoint-owned retry destinations.
- Check the generated guidance against the actual template routes during template verification.

## Capabilities

### New Capabilities

### Modified Capabilities

- `azure-functions-project-template` gains a verifiable route checklist in generated projects.

## Impact

Starter output, template tests and deployment documentation. No Azure resource changes, new runtime permissions or live Azure dependency.
