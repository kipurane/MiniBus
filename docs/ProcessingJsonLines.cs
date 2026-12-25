// Local diagnostic capture. Give each process a separate private file.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

public sealed class ProcessingJsonLines(string path) : ILoggerProvider, ILogger
{
    private const string Category = "MiniBus.Processing";
    private readonly object _gate = new();

    public ILogger CreateLogger(string categoryName) => categoryName == Category ? this : NullLogger.Instance;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information && logLevel < LogLevel.None;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public void Dispose() { }

    public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(level) || state is not IReadOnlyDictionary<string, object?> fields
            || !fields.ContainsKey("ProcessingOutcome")) return;

        var entry = new
        {
            Timestamp = DateTimeOffset.UtcNow,
            Category,
            TraceId = Activity.Current?.TraceId.ToString(),
            State = new
            {
                EndpointName = fields.GetValueOrDefault("EndpointName"),
                MessageId = fields.GetValueOrDefault("MessageId"),
                CorrelationId = fields.GetValueOrDefault("CorrelationId"),
                CausationId = fields.GetValueOrDefault("CausationId"),
                SagaCorrelationId = fields.GetValueOrDefault("SagaCorrelationId"),
                ProcessingOutcome = fields["ProcessingOutcome"],
                RetryAttempt = fields.GetValueOrDefault("RetryAttempt"),
                DelayedRetryAttempt = fields.GetValueOrDefault("DelayedRetryAttempt")
            }
        };
        try
        {
            lock (_gate)
            {
                File.AppendAllText(path, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("MiniBus diagnostic capture unavailable.");
        }
    }
}
