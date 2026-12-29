## Context

The adapter already scopes each attempt and settles one locked message. The integration runner discovers emulator facts in the Billing workflow fixture and owns teardown in isolated mode.

## Goals / Non-Goals

Exercise actual grouped receives and compare individual outcomes. Exclude sessions, SQL, delayed retry, automatic renewal and any new trigger API.

## Decisions

Use a dedicated emulator queue, preloaded commands, one sequential consumer and manual SDK actions. Record actual receive sizes because a limit allows partial returns. Count scoped handler instances and verify broker acknowledgements and DLQ identity. Use lock expiry minus local UTC after settlement as a conservative margin. Keep timing descriptive.

## Risks / Trade-offs

Emulator scheduling, clock skew and link startup affect measurements. Avoid relative timing assertions. Recommend single delivery until representative hosted measurements support a change.
