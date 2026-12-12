using MiniBus.Core.Headers;

namespace MiniBus.Core.Recoverability;

public static class MiniBusOriginalMessageId
{
    // Persistence and recovery must agree even when a sender supplied a different broker ID.
    public static string? Resolve(IReadOnlyDictionary<string, string> headers, string? transportMessageId)
    {
        ArgumentNullException.ThrowIfNull(headers);

        if (headers.TryGetValue(MiniBusRecoverabilityHeaderNames.OriginalMessageId, out var originalId)
            && !string.IsNullOrWhiteSpace(originalId))
        {
            return originalId;
        }

        if (headers.TryGetValue(MiniBusHeaderNames.MessageId, out var messageId)
            && !string.IsNullOrWhiteSpace(messageId))
        {
            return messageId;
        }

        return string.IsNullOrWhiteSpace(transportMessageId) ? null : transportMessageId;
    }
}
