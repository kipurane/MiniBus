namespace MiniBus.Tooling.Sql;

internal static class SqlToolingTextRedactor
{
    // Legacy LastError rows can contain arbitrary exception text, including secrets.
    public static string? Summarize(string? error) =>
        string.IsNullOrWhiteSpace(error) ? null : "SQL_OUTBOX_DISPATCH_FAILED";
}
