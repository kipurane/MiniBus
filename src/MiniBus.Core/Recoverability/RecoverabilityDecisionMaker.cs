using System.Collections.ObjectModel;
using System.Globalization;

namespace MiniBus.Core.Recoverability;

public sealed class RecoverabilityDecisionMaker
{
    public const string RetriesExhaustedDeadLetterReason = "MiniBus retries exhausted";
    public const string PermanentFailureDeadLetterReason = "MiniBus permanent failure";
    private const int MaxDeadLetterDescriptionLength = 4096;

    public static void ValidateRetryHeaders(IReadOnlyDictionary<string, string> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        if (ReadAttempts(headers, out _, out _) is { } invalidHeader)
        {
            throw new MiniBusInvalidRetryMetadataException(invalidHeader);
        }
    }

    public RecoverabilityDecision Decide(
        IReadOnlyDictionary<string, string> headers,
        MiniBusRecoverabilityOptions options,
        Exception exception,
        string receivedMessageId)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(exception);

        if (options.ImmediateRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Immediate retries cannot be negative.");
        }

        var invalidHeader = ReadAttempts(headers, out var currentImmediateAttempt, out var currentDelayedAttempt);
        var permanent = invalidHeader is not null || exception is IMiniBusPermanentFailure;

        if (!permanent && currentImmediateAttempt < options.ImmediateRetries
            && (options.ImmediateRetryBudget?.TryAcquire() ?? true))
        {
            var nextImmediateAttempt = currentImmediateAttempt + 1;
            var retryHeaders = CreateHeaders(
                headers,
                options,
                exception,
                receivedMessageId,
                nextImmediateAttempt,
                currentDelayedAttempt);

            return new RecoverabilityDecision(
                RecoverabilityDecisionKind.ImmediateRetry,
                retryHeaders,
                exception,
                nextImmediateAttempt,
                currentDelayedAttempt);
        }

        if (!permanent && currentDelayedAttempt < options.DelayedRetries.Count)
        {
            var nextDelayedAttempt = currentDelayedAttempt + 1;
            var retryHeaders = CreateHeaders(
                headers,
                options,
                exception,
                receivedMessageId,
                immediateAttempt: 0,
                delayedAttempt: nextDelayedAttempt);

            return new RecoverabilityDecision(
                RecoverabilityDecisionKind.DelayedRetry,
                retryHeaders,
                exception,
                ImmediateAttempt: 0,
                DelayedAttempt: nextDelayedAttempt,
                Delay: options.DelayedRetries[currentDelayedAttempt]);
        }

        var exhaustedHeaders = CreateHeaders(
            headers,
            options,
            exception,
            receivedMessageId,
            currentImmediateAttempt,
            currentDelayedAttempt);

        if (!options.DeadLetterAfterRetriesExhausted)
        {
            return new RecoverabilityDecision(
                RecoverabilityDecisionKind.Propagate,
                exhaustedHeaders,
                exception,
                currentImmediateAttempt,
                currentDelayedAttempt);
        }

        return new RecoverabilityDecision(
            RecoverabilityDecisionKind.DeadLetter,
            exhaustedHeaders,
            exception,
            currentImmediateAttempt,
            currentDelayedAttempt,
            DeadLetterReason: permanent ? PermanentFailureDeadLetterReason : RetriesExhaustedDeadLetterReason,
            DeadLetterDescription: CreateDeadLetterDescription(
                exhaustedHeaders,
                options,
                exception,
                currentImmediateAttempt,
                currentDelayedAttempt));
    }

    private static IReadOnlyDictionary<string, string> CreateHeaders(
        IReadOnlyDictionary<string, string> headers,
        MiniBusRecoverabilityOptions options,
        Exception exception,
        string receivedMessageId,
        int immediateAttempt,
        int delayedAttempt)
    {
        var updatedHeaders = new Dictionary<string, string>(headers, StringComparer.Ordinal)
        {
            [MiniBusRecoverabilityHeaderNames.ImmediateAttempt] = immediateAttempt.ToString(CultureInfo.InvariantCulture),
            [MiniBusRecoverabilityHeaderNames.DelayedAttempt] = delayedAttempt.ToString(CultureInfo.InvariantCulture),
            [MiniBusRecoverabilityHeaderNames.MaxImmediateAttempts] = options.ImmediateRetries.ToString(CultureInfo.InvariantCulture),
            [MiniBusRecoverabilityHeaderNames.MaxDelayedAttempts] = options.DelayedRetries.Count.ToString(CultureInfo.InvariantCulture),
            [MiniBusRecoverabilityHeaderNames.ExceptionType] = exception.GetType().FullName ?? exception.GetType().Name,
            [MiniBusRecoverabilityHeaderNames.ExceptionMessage] = options.RedactExceptionMessages ? "[REDACTED]" : exception.Message
        };

        if (options.RedactExceptionMessages)
        {
            foreach (var name in headers.Keys)
            {
                if (name.Equals(MiniBusRecoverabilityHeaderNames.ExceptionMessage, StringComparison.OrdinalIgnoreCase))
                {
                    updatedHeaders[name] = "[REDACTED]";
                }
            }
        }

        if (MiniBusOriginalMessageId.Resolve(headers, receivedMessageId) is { } originalId)
        {
            updatedHeaders[MiniBusRecoverabilityHeaderNames.OriginalMessageId] = originalId;
        }

        return new ReadOnlyDictionary<string, string>(updatedHeaders);
    }

    private static string CreateDeadLetterDescription(
        IReadOnlyDictionary<string, string> headers,
        MiniBusRecoverabilityOptions options,
        Exception exception,
        int immediateAttempt,
        int delayedAttempt)
    {
        headers.TryGetValue(MiniBusRecoverabilityHeaderNames.OriginalMessageId, out var originalMessageId);

        var description = string.Join(
            "; ",
            $"ExceptionType={exception.GetType().FullName ?? exception.GetType().Name}",
            $"ExceptionMessage={headers[MiniBusRecoverabilityHeaderNames.ExceptionMessage]}",
            $"ImmediateAttempt={immediateAttempt}",
            $"DelayedAttempt={delayedAttempt}",
            $"MaxImmediateAttempts={options.ImmediateRetries}",
            $"MaxDelayedAttempts={options.DelayedRetries.Count}",
            $"OriginalMessageId={originalMessageId ?? string.Empty}");

        return description.Length <= MaxDeadLetterDescriptionLength
            ? description
            : description[..MaxDeadLetterDescriptionLength];
    }

    private static string? ReadAttempts(
        IReadOnlyDictionary<string, string> headers, out int immediate, out int delayed)
    {
        static string? Read(IReadOnlyDictionary<string, string> headers, string name, out int value)
        {
            value = 0;
            return headers.TryGetValue(name, out var raw)
                && !int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value)
                ? name : null;
        }

        var immediateError = Read(headers, MiniBusRecoverabilityHeaderNames.ImmediateAttempt, out immediate);
        var delayedError = Read(headers, MiniBusRecoverabilityHeaderNames.DelayedAttempt, out delayed);
        return immediateError ?? delayedError
            ?? Read(headers, MiniBusRecoverabilityHeaderNames.MaxImmediateAttempts, out _)
            ?? Read(headers, MiniBusRecoverabilityHeaderNames.MaxDelayedAttempts, out _);
    }
}
