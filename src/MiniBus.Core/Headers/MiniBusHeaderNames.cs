namespace MiniBus.Core.Headers;

public static class MiniBusHeaderNames
{
    public static bool IsValidSessionId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    public static void ValidateSessionId(string? value)
    {
        if (!IsValidSessionId(value))
        {
            throw new ArgumentException("Session ID must be nonblank and at most 128 characters.", nameof(value));
        }
    }

    public const string SessionId = "MiniBus.SessionId";
    public const string MessageId = "MiniBus.MessageId";
    public const string MessageType = "MiniBus.MessageType";
    public const string EnclosedMessageTypes = "MiniBus.EnclosedMessageTypes";
    public const string CorrelationId = "MiniBus.CorrelationId";
    public const string CausationId = "MiniBus.CausationId";
    public const string ContentType = "MiniBus.ContentType";
}
