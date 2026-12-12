# Design

## Context

The processor owns attempts, the scheduler needs a resolved type and the audit writer runs before final settlement. The current scheduler and audit paths repeat fallible metadata parsing.

## Goals / Non-Goals

Keep policy independent of Azure, preserve cancellation and settlement ownership, and avoid additional infrastructure. Broker redeliveries, host concurrency, application logs and existing records remain outside this policy.

## Decisions

- Check the inbox first to preserve duplicate completion after a mapping is retired. Validate the envelope before any payload read. Cache the reference and type for scheduling and audit. If opening the inbox fails, validate before deciding whether to schedule. A duplicate needs only a best-effort metadata read for audit. Rejecting invalid envelopes ahead of the inbox check would send already committed work to the dead-letter queue.
- Mark specific exception types as permanent. Applications can implement the same marker. Broad exception filters could misclassify transient handler or storage failures. Use a minimal audit for rejected metadata and preserve writer failures.
- Use an optional, thread-safe fixed-window budget shared by the endpoint configuration. It limits immediate retry decisions with a monotonic clock and no sleeping under a broker lock. Allow the existing finite delay list to absorb pressure.
- Filter copies at the handler output, inbox and audit boundaries so processing and same-message retries keep application data. Redact exception text on request, including processor telemetry, while preserving the original exception object. SQL dispatch runs independently and has its own error policy.

## Risks / Trade-offs

- A shared budget can reduce retries for unrelated handlers. Configure it per endpoint, allow for window boundaries and scale-out, and provide delayed retries.
- A denylist cannot recognize arbitrary secrets. Configure application-specific names and disable body capture for sensitive payloads. Treat broker originals and retry copies as sensitive.

## Migration Plan

Review propagated headers and invalid counter producers before upgrading. Opt in to retry limits and redaction on each processing or dispatcher host. Rollback requires no schema migration. Previously recorded values and already settled messages are unchanged.
