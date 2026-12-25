namespace MiniBus.Tooling.Cli;

internal static class MiniBusToolingCliHelp
{
    public const string Text = """
        MiniBus local tooling

        Usage:
          Set MINIBUS_TOOLING_SQL_CONNECTION_STRING for SQL commands.
          minibus [--schema MiniBus] [--format table|json] <command>
          minibus broker <command> [--format table|json]

        Commands:
          diagnostics --logs FILE --by message|correlation|causation|trace|saga --id ID
                      [--outbox FILE] [--trace-base HTTPS_URL] [--include-identifiers]
                                        Join local processing JSON Lines and SQL outbox JSON (JSON output)
          doctor [--format table|json]  Inspect deployment using MINIBUS_TOOLING_DEPLOYMENT_FILE
          health [--format json]        Show operational health and source times
          inbox list                    List SQL inbox records
          outbox list                   List SQL outbox records
          sagas diagnose --correlation-id ID --input FILE [--include-identifiers]
                                        Compare saga ages and show related evidence (JSON)
          sagas list                    List SQL saga records
          show message --message-id ID  Show best-effort SQL timeline for a message
          show correlation --correlation-id ID
                                        Show best-effort SQL timeline for a correlation
          outbox drain --max-batches N  Run an explicit bounded outbox drain when a host supplies dispatch dependencies

        Service Bus commands:
          broker queues                 List queues and available counts
          broker topics                 List topics
          broker subscriptions --topic NAME
                                        List subscriptions and available counts
          broker dlq group --queue NAME [--limit N] [--trace-base HTTPS_URL]
          broker dlq group --topic NAME --subscription NAME [--limit N] [--trace-base HTTPS_URL]
                                        Group sampled failures by reason and message type
          broker dlq peek --queue NAME [--limit N]
          broker dlq peek --topic NAME --subscription NAME [--limit N]
                                        Peek at metadata in one dead-letter queue (default 20, maximum 100)

        Service Bus connection settings:
          Inventory: MINIBUS_TOOLING_SERVICEBUS_MANAGEMENT_CONNECTION_STRING
          DLQ peek/group: MINIBUS_TOOLING_SERVICEBUS_CONNECTION_STRING

        Common SQL filters:
          --cursor TOKEN (lists)
          --message-type NAME (outbox list)
          --endpoint NAME
          --message-id ID
          --correlation-id ID
          --status STATUS
            Outbox: Pending, Claimed, RetryScheduled, RetryDue, ExpiredClaim, Quarantined, Dispatched, Failed
            Expiry requires MINIBUS_TOOLING_OUTBOX_CLAIM_LEASE_SECONDS
          --from UTC
          --to UTC
          --limit N
        """;
}
