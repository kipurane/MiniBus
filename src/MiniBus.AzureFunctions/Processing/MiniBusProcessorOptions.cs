using MiniBus.Core.Recoverability;
using MiniBus.Core.Persistence;
using MiniBus.Core.Identity;

namespace MiniBus.AzureFunctions.Processing;

public sealed class MiniBusProcessorOptions
{
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    public string EndpointName { get; set; } = "MiniBus";

    public ISet<string> SensitiveHeaders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "Api-Key", "X-Functions-Key"
    };

    public bool EnableSagas { get; set; }

    public MiniBusPersistenceOptions Persistence { get; } = new();

    public MiniBusRecoverabilityOptions Recoverability { get; } = new();

    public MiniBusAuditOptions Audit { get; } = new();

    public MiniBusMessageIdentityRegistry MessageIdentities { get; } = new();

    internal Dictionary<string, string> CreateDiagnosticHeaders(IReadOnlyDictionary<string, string> headers)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in headers)
        {
            if (!SensitiveHeaders.Contains(name))
            {
                result[name] = Recoverability.RedactExceptionMessages
                    && name.Equals(MiniBusRecoverabilityHeaderNames.ExceptionMessage, StringComparison.OrdinalIgnoreCase)
                    ? "[REDACTED]" : value;
            }
        }

        return result;
    }

    internal PersistenceMode GetPersistenceMode() =>
        (Persistence.EnableInbox, Persistence.EnableOutbox) switch
        {
            (true, true) => PersistenceMode.InboxAndOutbox,
            (true, false) => PersistenceMode.InboxOnly,
            (false, false) => PersistenceMode.Disabled,
            (false, true) => throw new InvalidOperationException(
                "MiniBus EnableOutbox requires EnableInbox. Enable the inbox or disable both switches.")
        };
}

internal enum PersistenceMode
{
    Disabled,
    InboxOnly,
    InboxAndOutbox
}
