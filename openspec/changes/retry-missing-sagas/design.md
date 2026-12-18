## Context

SagaInvoker loads state after ordinary handlers and before persistence commit. Missing and completed records currently both return.

## Goals / Non-Goals

Allow selected follow-ups to wait for a starter. Keep transport scheduling, retry limits and settlement outside Core. No new retry counter or persistence contract.

## Decisions

Keep existing mapper signatures and add overloads for continuing correlations and finders. A missing record under Retry raises a typed exception containing type names only. Check completed records first and exclude runtime ISagaTimeout messages even for broad mappings. The processor disposes the failed session and applies normal recoverability. Direct callers own exception handling.

## Risks / Trade-offs

The entire delivery repeats, including earlier direct effects. Applications need idempotent handlers or transactional effects. A deleted completion record looks absent, so retain terminal state through the replay window.
