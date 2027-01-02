using System.Globalization;
using MiniBus.Tooling.AzureServiceBus;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;
using Microsoft.AspNetCore.Mvc;

namespace MiniBus.Tooling.Web;

public static class MiniBusToolingWebEndpoints
{
    private const string UnsupportedTitle = "Tooling provider cannot answer this request.";
    private const string InvalidTitle = "Invalid tooling query.";

    public static IEndpointRouteBuilder MapMiniBusToolingWebApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var api = endpoints.MapGroup("/api/tooling")
            .WithTags("MiniBus Tooling")
            .AddEndpointFilter<ToolingAccessFilter>();

        api.MapGet("/session", (HttpContext http) =>
        {
            var scope = http.Items[typeof(SharedToolingAccess)] as SharedToolingAccess;
            return Results.Ok(new
            {
                Environment = scope?.Environment ?? "Local",
                scope?.Endpoint,
                Bindings = scope is null ? http.RequestServices.GetService<CatalogBindings>() : null,
                Role = scope?.Role.ToString(),
                SharedCatalog = SharedCatalogSource.For(http) is { Count: > 0 },
                CanPeek = scope is null || (scope.Role >= ToolingRole.Operator && !string.IsNullOrWhiteSpace(scope.Entity))
            });
        }).WithMetadata(new SharedRead("Session"));

        api.MapGet("/export/inbox", ExportInboxAsync)
            .WithMetadata(new SharedRead("ExportInbox", ToolingRole.Administrator));
        api.MapGet("/export/sagas", ExportSagasAsync);
        api.MapGet("/export/outbox", ExportOutboxAsync)
            .WithMetadata(new SharedRead("ExportOutbox", ToolingRole.Administrator));

        api.MapGet("/quarantine-risk", QuarantineRisk.ReadAsync);
        api.MapGet("/catalog/activity", CatalogActivity.ReadAsync);
        api.MapGet("/catalog", async (HttpContext http, IConfiguration configuration, CancellationToken token) =>
        {
            try
            {
                if (SharedCatalogSource.For(http) is { } sources)
                    return await SharedCatalogSource.ReadAsync(sources, token);

                var path = configuration["MiniBus:Tooling:CatalogFile"];
                if (string.IsNullOrWhiteSpace(path)) return Results.NotFound();
                var json = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                return Results.Ok(MiniBusEndpointCatalog.Load(json));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or InvalidDataException or ArgumentException or NotSupportedException)
            {
                return Results.Problem("Endpoint catalog unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }).WithMetadata(new SharedRead("Catalog"));

        api.MapGet("/health", (DateTimeOffset? since, HttpContext http, IConfiguration configuration, CancellationToken token) =>
            MiniBusHealth.ReadAsync(
                async ct => http.RequestServices.GetService<SqlMiniBusToolingReader>() is { } sql
                    ? await sql.ReadHealthAsync(since, ct).ConfigureAwait(false) : null,
                () => http.RequestServices.GetService<IMiniBusBrokerInventoryReader>(),
                configuration["MiniBus:Tooling:ProcessingFile"], token));

        api.MapGet("/inbox", ListInboxAsync)
            .WithMetadata(new SharedRead("ListInbox"))
            .WithName("ListMiniBusInboxRecords");
        api.MapGet("/inbox/{messageId}", GetInboxDetailAsync)
            .WithMetadata(new SharedRead("GetInboxDetail"))
            .WithName("GetMiniBusInboxRecord");

        api.MapGet("/outbox", ListOutboxAsync)
            .WithMetadata(new SharedRead("ListOutbox"))
            .WithName("ListMiniBusOutboxRecords");
        api.MapGet("/outbox/{messageId}", GetOutboxDetailAsync)
            .WithMetadata(new SharedRead("GetOutboxDetail"))
            .WithName("GetMiniBusOutboxRecord");

        api.MapGet("/sagas", ListSagasAsync)
            .WithName("ListMiniBusSagaRecords");
        api.MapGet("/sagas/{correlationId}", GetSagaDetailAsync)
            .WithName("GetMiniBusSagaRecord");

        api.MapGet("/timeline/message/{messageId}", GetMessageTimelineAsync)
            .WithName("GetMiniBusMessageTimeline");
        api.MapGet("/timeline/correlation/{correlationId}", GetCorrelationTimelineAsync)
            .WithName("GetMiniBusCorrelationTimeline");

        api.MapGet("/dead-letters", PeekDeadLettersAsync)
            .WithMetadata(new SharedRead("Peek", ToolingRole.Operator))
            .WithName("PeekMiniBusDeadLetters");

        return endpoints;
    }

    private static async Task<IResult> PeekDeadLettersAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var query = request.Query;
        string? queue = query["queue"];
        string? topic = query["topic"];
        string? subscription = query["subscription"];
        var limit = 20;
        if (query.Any(pair => pair.Value.Count != 1
                || pair.Key.ToLowerInvariant() is not ("queue" or "topic" or "subscription" or "limit" or "groups"))
            || (query.ContainsKey("groups") && query["groups"] != "true")
            || (queue is null
                ? string.IsNullOrWhiteSpace(topic) || string.IsNullOrWhiteSpace(subscription)
                : string.IsNullOrWhiteSpace(queue) || topic != null || subscription != null)
            || (query.TryGetValue("limit", out var rawLimit)
                && (!int.TryParse(rawLimit, NumberStyles.None, CultureInfo.InvariantCulture, out limit)
                    || limit is < 1 or > AzureServiceBusDeadLetterReader.MaximumPeekLimit)))
        {
            return Results.Problem("Specify a queue or both topic and subscription, with a limit of 1 to 100.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            // Resolve lazily so invalid broker settings cannot break SQL or bypass sanitized diagnostics.
            var reader = request.HttpContext.RequestServices.GetService<IMiniBusDeadLetterReader>();
            if (reader is null)
            {
                return Results.Problem("Service Bus inspection is not configured.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var messages = await reader.PeekAsync(queue ?? subscription!, topic, limit, cancellationToken)
                .ConfigureAwait(false);
            var sample = messages.Take(limit).ToArray();
            var rows = sample.Select(message => new
            {
                message.MessageId,
                message.CorrelationId,
                message.EnqueuedUtc,
                SequenceNumber = message.SequenceNumber.ToString(CultureInfo.InvariantCulture),
                message.MessageIdentity
            });
            if (!query.ContainsKey("groups"))
                return Results.Ok(rows);

            return await DeadLetterInvestigation.CreateAsync(request.HttpContext.RequestServices,
                queue ?? subscription!, topic, limit, sample, rows, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Results.Problem(ServiceBusInspectionDiagnostics.Describe(exception),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> ExportInboxAsync(
        [AsParameters] MiniBusToolingQueryParameters parameters,
        [FromServices] IMiniBusInboxToolingReader reader,
        CancellationToken cancellationToken)
    {
        var result = Protect(await reader.ListAsync(parameters.ToFilter(), cancellationToken), parameters);
        return Export(result, row => new { row.ProcessedUtc });
    }

    private static async Task<IResult> ExportSagasAsync(
        [AsParameters] MiniBusToolingQueryParameters parameters,
        [FromServices] IMiniBusSagaToolingReader reader,
        CancellationToken cancellationToken)
    {
        var result = await reader.ListAsync(parameters.ToFilter(), cancellationToken);
        return Export(result, row => new { row.CreatedUtc, row.UpdatedUtc, row.IsCompleted, row.CompletedUtc });
    }

    private static async Task<IResult> ExportOutboxAsync(
        [AsParameters] MiniBusToolingQueryParameters parameters,
        [FromServices] IMiniBusOutboxToolingReader reader,
        CancellationToken cancellationToken)
    {
        var result = Protect(await reader.ListAsync(parameters.ToFilter(), cancellationToken), parameters);
        return Export(result, row => new { row.StatusName, row.CreatedUtc, row.AttemptCount, row.DispatchedUtc });
    }

    private static IResult Export<T>(MiniBusToolingQueryResult<T> result, Func<T, object> project)
    {
        if (!result.IsSupported) return Results.BadRequest();
        return new PageResult(Results.Ok(result.Records.Select(project)), result.IsTruncated, null);
    }

    private sealed class PageResult(IResult body, bool truncated, string? cursor) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            if (truncated) httpContext.Response.Headers["X-MiniBus-Truncated"] = "true";
            if (cursor != null) httpContext.Response.Headers["X-MiniBus-Next-Cursor"] = cursor;
            return body.ExecuteAsync(httpContext);
        }
    }

    private static MiniBusToolingQueryResult<T> Protect<T>(
        MiniBusToolingQueryResult<T> result, MiniBusToolingQueryParameters parameters)
    {
        if (parameters.SharedEndpoint is not { } endpoint) return result;
        if (!result.IsSupported) return MiniBusToolingQueryResult<T>.Unsupported("Unsupported query.");

        var records = new List<T>();
        foreach (var record in result.Records)
        {
            object? safe = record switch
            {
                MiniBusInboxRecord inbox when inbox.EndpointName == endpoint =>
                    inbox with { Headers = new Dictionary<string, string>() },
                MiniBusOutboxRecord outbox when outbox.EndpointName == endpoint =>
                    outbox with { Headers = new Dictionary<string, string>(), LastErrorSummary = null },
                _ => null
            };
            if (safe is T item) records.Add(item);
        }
        return result with { Records = records };
    }

    public static async Task<IResult> ListInboxAsync(
        [AsParameters]
        MiniBusToolingQueryParameters parameters,
        [FromServices]
        IMiniBusInboxToolingReader reader,
        CancellationToken cancellationToken = default)
    {
        var result = await reader.ListAsync(parameters.ToFilter(), cancellationToken).ConfigureAwait(false);
        return ToQueryResult(Protect(result, parameters));
    }

    public static async Task<IResult> GetInboxDetailAsync(
        string messageId,
        [AsParameters]
        MiniBusToolingQueryParameters parameters,
        [FromServices]
        IMiniBusInboxToolingReader reader,
        CancellationToken cancellationToken = default)
    {
        var result = await reader.ListAsync(
                parameters.ToFilter() with { MessageId = messageId, Limit = 1 },
                cancellationToken)
            .ConfigureAwait(false);
        return ToDetailResult(Protect(result, parameters), record => string.Equals(record.MessageId, messageId, StringComparison.Ordinal));
    }

    public static async Task<IResult> ListOutboxAsync(
        [AsParameters]
        MiniBusToolingQueryParameters parameters,
        [FromServices]
        IMiniBusOutboxToolingReader reader,
        CancellationToken cancellationToken = default)
    {
        var result = await reader.ListAsync(parameters.ToFilter(), cancellationToken).ConfigureAwait(false);
        return ToQueryResult(Protect(result, parameters));
    }

    public static async Task<IResult> GetOutboxDetailAsync(
        string messageId,
        [AsParameters]
        MiniBusToolingQueryParameters parameters,
        [FromServices]
        IMiniBusOutboxToolingReader reader,
        CancellationToken cancellationToken = default)
    {
        var result = await reader.ListAsync(
                parameters.ToFilter() with { MessageId = messageId, Limit = 1 },
                cancellationToken)
            .ConfigureAwait(false);
        return ToDetailResult(
            Protect(result, parameters),
            record => string.Equals(record.OutgoingMessageId, messageId, StringComparison.Ordinal)
                      || string.Equals(record.IncomingMessageId, messageId, StringComparison.Ordinal));
    }

    public static async Task<IResult> ListSagasAsync(
        [AsParameters]
        MiniBusToolingQueryParameters parameters,
        [FromServices]
        IMiniBusSagaToolingReader reader,
        CancellationToken cancellationToken = default)
    {
        var result = await reader.ListAsync(parameters.ToFilter(), cancellationToken).ConfigureAwait(false);
        return ToQueryResult(result);
    }

    public static async Task<IResult> GetSagaDetailAsync(
        string correlationId,
        [AsParameters]
        MiniBusToolingQueryParameters parameters,
        [FromServices]
        IMiniBusSagaToolingReader reader,
        CancellationToken cancellationToken = default)
    {
        var result = await reader.ListAsync(
                parameters.ToFilter() with { CorrelationId = correlationId, Limit = 1 },
                cancellationToken)
            .ConfigureAwait(false);
        return ToDetailResult(
            result,
            record => string.Equals(record.CorrelationId, correlationId, StringComparison.Ordinal));
    }

    public static async Task<IResult> GetMessageTimelineAsync(
        string messageId,
        [AsParameters]
        MiniBusToolingQueryParameters parameters,
        [FromServices]
        IMiniBusTimelineToolingReader reader,
        CancellationToken cancellationToken = default)
    {
        var query = CreateTimelineQuery(parameters) with { MessageId = messageId };
        return await ReadTimelineAsync(query, reader, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IResult> GetCorrelationTimelineAsync(
        string correlationId,
        [AsParameters]
        MiniBusToolingQueryParameters parameters,
        [FromServices]
        IMiniBusTimelineToolingReader reader,
        CancellationToken cancellationToken = default)
    {
        var query = CreateTimelineQuery(parameters) with { CorrelationId = correlationId };
        return await ReadTimelineAsync(query, reader, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IResult> ReadTimelineAsync(
        MiniBusTimelineQuery query,
        IMiniBusTimelineToolingReader reader,
        CancellationToken cancellationToken)
    {
        var validation = query.Validate();
        if (!validation.IsValid)
        {
            return Results.Problem(validation.Error, statusCode: StatusCodes.Status400BadRequest, title: InvalidTitle);
        }

        var timeline = await reader.ReadAsync(query, cancellationToken).ConfigureAwait(false);
        return Results.Ok(timeline);
    }

    private static MiniBusTimelineQuery CreateTimelineQuery(MiniBusToolingQueryParameters parameters)
    {
        return new MiniBusTimelineQuery
        {
            FromUtc = parameters.From,
            ToUtc = parameters.To,
            Limit = parameters.Limit
        };
    }

    private static IResult ToQueryResult<T>(MiniBusToolingQueryResult<T> result)
    {
        return result.IsSupported
            ? new PageResult(Results.Ok(result.Records), result.IsTruncated, result.NextCursor)
            : Results.Problem(
                result.UnsupportedReason,
                statusCode: StatusCodes.Status400BadRequest,
                title: UnsupportedTitle);
    }

    private static IResult ToDetailResult<T>(
        MiniBusToolingQueryResult<T> result,
        Func<T, bool> predicate)
    {
        if (!result.IsSupported)
        {
            return Results.Problem(
                result.UnsupportedReason,
                statusCode: StatusCodes.Status400BadRequest,
                title: UnsupportedTitle);
        }

        var record = result.Records.FirstOrDefault(predicate);
        return record is null ? Results.NotFound() : Results.Ok(record);
    }
}
