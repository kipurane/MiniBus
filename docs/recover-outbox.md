# Recover one quarantined SQL outbox operation

Use this procedure only after fixing the cause, such as a missing route or unavailable broker. It releases one existing row to its normal dispatcher. A running worker can send immediately. Requeueing cannot undo a send.

[Effectively-once processing](../README.md#designing-for-duplicate-delivery) depends on each receiver. Requeueing preserves the outgoing ID, but an expired inbox record can let a handler run again. For a payment, check the original payment key against the provider’s ledger and confirm its idempotency window still covers the retry. If the charge is uncertain, reconcile it with the payment owner before confirming.

## Install once as DBA

Apply migrations through 005 first. Review [recover-outbox.sql](recover-outbox.sql) and run it in the target database with a client that understands `GO`. Adapt the MiniBus schema and Outbox table references for custom deployments. Schedule table maintenance for the added rowversion column. If the table already has a rowversion, reuse its name in the procedure and omit the ALTER. Keep the tables and procedure under the same owner.

Grant only execution to a named operator trusted for **all endpoints in this table**. Use individual logins, no pooled service identity. Check inherited grants including schema-wide EXECUTE. Exclude viewers, web hosts and dispatchers from recovery privileges and restrict direct writes to the audit table. The following grant assumes an existing operator user.

```sql
GRANT EXECUTE ON OBJECT::MiniBus.RecoverOutbox TO [IncidentOperator];
```

Retain and back up MiniBus.OutboxRecovery for the investigation window independently of outbox cleanup. Revoke the grant to disable access. Keep the audit history.

## Preview and reconcile

For a read-only check, open the [local duplicate risk preview](../src/MiniBus.Tooling.Web/README.md#quarantine-duplicate-risk). It compares supplied broker and ledger evidence with current SQL inbox records. The SQL procedure below separately records a recovery ticket.

1. Confirm the environment, database, endpoint and operation ID from [quarantine monitoring](../src/MiniBus.Persistence.Sql/README.md#retries-and-quarantine). Have a privileged investigator check the failure and verify the repair and any referenced payload. Use an autocommit session with a finite command timeout.
2. Run only the preview with the actual operation ID. It records a ticket without changing dispatch state. Verify the endpoint, outgoing message ID, attempts and quarantine time.

```sql
EXEC MiniBus.RecoverOutbox @Id = '11111111-1111-1111-1111-111111111111';
```

3. **Check for prior effects before confirming.** A crash after broker acceptance leaves DispatchedUtc empty. A later lease retry can fail and quarantine the same row. Search broker and consumer traces by OutgoingMessageId and compare each subscriber's inbox and business ledger. Repeated accepts or deliveries indicate duplicate risk. Count distinct effects such as charges for the order against the intended count. Missing logs cannot rule out delivery.
4. Broker duplicate detection depends on configuration and its time window. A retained SQL inbox entry suppresses the same message ID at that receiving endpoint. After cleanup, at another endpoint or without an inbox, require business idempotency such as a unique payment key. Check external effects independently. If replay could repeat an irreversible effect, stop and reconcile with the application owner.

## Confirm and verify

Use the same login and ID, paste the preview ticket, and supply a short non-sensitive incident reference and repair reason. The reason is stored verbatim. Run once.

```sql
EXEC MiniBus.RecoverOutbox
    @Id = '11111111-1111-1111-1111-111111111111',
    @Ticket = '22222222-2222-2222-2222-222222222222',
    @Confirm = 1, @Reason = N'INC-42 route repaired and ledger checked';
```

A conflict means the row changed or disappeared. Start again with investigation. A requeued row keeps its outgoing ID, payload, schedule and attempt count. The next claim increments that count so late workers cannot settle a new claim. Another failure can immediately quarantine it again.

After a timeout or lost response, have an authorized auditor check the ticket before taking further action. A preview alone confirms no completed recovery on that ticket. Wait for any in-flight call to finish. Requeued records the SQL decision only. Check dispatch progress and repeat the downstream ledger check even after dispatch succeeds.

```sql
SELECT a.OperatorLogin, a.PreviewUtc, a.DecisionUtc, a.Reason, a.Outcome,
       a.Id, a.EndpointName, a.OutgoingMessageId, a.AttemptCount AS AttemptsBefore,
       o.AttemptCount, o.ClaimedUtc, o.QuarantinedUtc, o.DispatchedUtc
FROM MiniBus.OutboxRecovery AS a
LEFT JOIN MiniBus.Outbox AS o ON o.Id = a.Id
WHERE a.Ticket = '22222222-2222-2222-2222-222222222222';
```
