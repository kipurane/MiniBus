using MiniBus.Core.Recoverability;

namespace MiniBus.Core.Headers;

/// <summary>Header rules shared by receiving, recovery and outgoing message preparation.</summary>
public static class MiniBusMessageHeaders
{
    public static string? ResolveCorrelationId(
        IReadOnlyDictionary<string, string> headers,
        string? transportCorrelationId,
        string? transportMessageId)
    {
        ArgumentNullException.ThrowIfNull(headers);
        if (headers.TryGetValue(MiniBusHeaderNames.CorrelationId, out var value) && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        return !string.IsNullOrWhiteSpace(transportCorrelationId)
            ? transportCorrelationId
            : MiniBusOriginalMessageId.Resolve(headers, transportMessageId);
    }

    public static bool IsRecoveryOrClaimCheckHeader(string name) =>
        name == MiniBusRecoverabilityHeaderNames.OriginalMessageId
        || name.StartsWith("MiniBus.Retry.", StringComparison.Ordinal)
        || name.StartsWith("MiniBus.Exception.", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MiniBus.ClaimCheck.", StringComparison.Ordinal);

    public static IReadOnlyDictionary<string, string> ForChild(
        IReadOnlyDictionary<string, string> received,
        string correlationId,
        string causationId,
        ISet<string> sensitiveHeaders)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [MiniBusHeaderNames.CorrelationId] = correlationId,
            [MiniBusHeaderNames.CausationId] = causationId
        };

        foreach (var (name, value) in received)
        {
            if (name is MiniBusHeaderNames.MessageId or MiniBusHeaderNames.MessageType
                or MiniBusHeaderNames.EnclosedMessageTypes or MiniBusHeaderNames.ContentType
                || IsRecoveryOrClaimCheckHeader(name) || sensitiveHeaders.Contains(name))
            {
                continue;
            }

            headers.TryAdd(name, value);
        }

        return headers;
    }

    public static Dictionary<string, string> WithMessageId(
        IReadOnlyDictionary<string, string> headers, string messageId) =>
        new(headers, StringComparer.Ordinal) { [MiniBusHeaderNames.MessageId] = messageId };
}
