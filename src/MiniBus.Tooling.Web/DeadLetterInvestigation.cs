using System.Globalization;
using Azure.Messaging.ServiceBus;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Web;

internal static class DeadLetterInvestigation
{
    internal static async Task<IResult> CreateAsync(IServiceProvider services, string entity, string? topic,
        int limit, MiniBusDeadLetterMessage[] sample, IEnumerable<object> rows, CancellationToken cancellationToken)
    {
        var observedUtc = DateTimeOffset.UtcNow;
        var settings = services.GetRequiredService<IConfiguration>().GetSection("MiniBus:Tooling:ServiceBus");
        var viewer = Uri.TryCreate(settings["TraceBase"], UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.Query.Length == 0
            && uri.Fragment.Length == 0 ? uri.AbsoluteUri.TrimEnd('/') : null;
        var depth = await ReadDepthAsync(services, entity, topic, cancellationToken);
        return Results.Ok(new
        {
            Entity = entity, Topic = topic, Limit = limit, ObservedUtc = observedUtc, Depth = depth,
            Messages = rows,
            Groups = MiniBusDeadLetterGroup.FromEndpointSample(sample).Select(group => new
            {
                Reason = group.Reason.ToString(),
                group.MessageType,
                group.Count,
                group.EnqueuedByHourUtc,
                group.MissingEnqueueCount,
                Samples = group.Samples.Select(item => new
                {
                    SequenceNumber = item.SequenceNumber.ToString(CultureInfo.InvariantCulture),
                    item.DeliveryCount,
                    item.TraceId,
                    TraceLink = viewer != null && item.TraceId != null ? $"{viewer}/{item.TraceId}" : null
                })
            })
        });
    }

    internal sealed record DepthSource(IMiniBusBrokerInventoryReader? Reader);

    internal static DepthSource ResolveDepthSource(IServiceProvider services, string? listen, string? management)
    {
        if (!string.IsNullOrWhiteSpace(listen) && !string.IsNullOrWhiteSpace(management)
            && !SameNamespace(listen, management))
            return new(null);

        return new(services.GetService<IMiniBusBrokerInventoryReader>());
    }

    private static bool SameNamespace(string listen, string management)
    {
        var source = ServiceBusConnectionStringProperties.Parse(listen);
        var inventory = ServiceBusConnectionStringProperties.Parse(management);

        // The default emulator exposes its administration API on a separate port.
        return source.Endpoint == inventory.Endpoint || (source.Endpoint.IsLoopback
            && source.Endpoint.Host == inventory.Endpoint.Host && source.Endpoint.Port is -1 or 5672
            && inventory.Endpoint.Port == 5300);
    }

    private sealed record Depth(long Count, DateTimeOffset ObservedUtc);

    private static async Task<Depth?> ReadDepthAsync(IServiceProvider services,
        string entity, string? topic, CancellationToken cancellationToken)
    {
        try
        {
            var inventory = services.GetRequiredService<DepthSource>().Reader;
            if (inventory is null)
                return null;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var entries = topic is null
                ? await inventory.ListQueuesAsync(timeout.Token)
                : await inventory.ListSubscriptionsAsync(topic, timeout.Token);
            var match = entries.SingleOrDefault(entry => entry.Name == entity && entry.Topic == topic);
            return match?.DeadLetterMessageCount is long count ? new Depth(count, DateTimeOffset.UtcNow) : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Management access is optional and must never suppress a successful Listen peek.
            return null;
        }
    }
}
