using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;

namespace MiniBus.Tooling.AzureServiceBus.Tests;

public sealed class InventoryReaderTests
{
    [Fact]
    public async Task ListQueues_PreservesReportedZeroAndDeadLetterCount()
    {
        var reader = new AzureServiceBusInventoryReader(new AdministrationClient());
        var queue = Assert.Single(await reader.ListQueuesAsync());

        Assert.Equal("billing", queue.Name);
        Assert.Equal(0, queue.ActiveMessageCount);
        Assert.Equal(3, queue.DeadLetterMessageCount);
    }

    [Fact]
    public async Task ListQueues_UsesEntityListWhenRuntimeOperationIsUnsupported()
    {
        var reader = new AzureServiceBusInventoryReader(new AdministrationClient
        {
            RuntimeError = new RequestFailedException(501, "Unsupported")
        });

        var queue = Assert.Single(await reader.ListQueuesAsync());

        Assert.Equal("billing", queue.Name);
        Assert.Null(queue.ActiveMessageCount);
        Assert.Null(queue.DeadLetterMessageCount);
    }

    [Fact]
    public async Task ListQueues_UsesFallbackForWrappedUnsupportedResponse()
    {
        var reader = new AzureServiceBusInventoryReader(new AdministrationClient
        {
            RuntimeError = new ServiceBusException(true, "error", innerException: new RequestFailedException(501, "unsupported"))
        });
        Assert.Null(Assert.Single(await reader.ListQueuesAsync()).ActiveMessageCount);
    }

    [Fact]
    public async Task ListQueues_DoesNotFallBackOnAuthorizationFailure()
    {
        var reader = new AzureServiceBusInventoryReader(new AdministrationClient
        {
            RuntimeError = new UnauthorizedAccessException()
        });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reader.ListQueuesAsync());
    }

    [Fact]
    public async Task ListSubscriptions_PassesTopicAndCancellationAndMapsCounts()
    {
        using var cancellation = new CancellationTokenSource();
        var client = new AdministrationClient();
        var reader = new AzureServiceBusInventoryReader(client);

        var subscription = Assert.Single(await reader.ListSubscriptionsAsync("orders", cancellation.Token));

        Assert.Equal(("orders", cancellation.Token), client.SubscriptionQuery);
        Assert.Equal("orders", subscription.Topic);
        Assert.Equal("billing", subscription.Name);
        Assert.Equal(5, subscription.ActiveMessageCount);
        Assert.Equal(0, subscription.DeadLetterMessageCount);
    }

    [Theory]
    [InlineData(501, 1, 500, true)]
    [InlineData(500, 1, 500, false)]
    [InlineData(1, 11, 10, true)]
    public async Task Inventory_StopsAtEntityOrPageBudget(int size, int pages, int expected, bool truncated)
    {
        var reader = new AzureServiceBusInventoryReader(new PagedClient(size, pages));
        var result = Assert.IsType<Core.BrokerInventoryPage>(await reader.ListQueuesAsync());
        Assert.Equal(expected, result.Count);
        Assert.Equal(truncated, result.IsTruncated);
    }

    private sealed class PagedClient(int size, int pages) : ServiceBusAdministrationClient
    {
        public override AsyncPageable<QueueRuntimeProperties> GetQueuesRuntimePropertiesAsync(
            CancellationToken cancellationToken = default) =>
            AsyncPageable<QueueRuntimeProperties>.FromPages(Enumerable.Range(1, pages).Select(index =>
                Page<QueueRuntimeProperties>.FromValues(Enumerable.Range(1, size).Select(i =>
                    ServiceBusModelFactory.QueueRuntimeProperties($"q{index}-{i}", 0, 0, 3, 0, 0, 3, 0,
                        default, default, default)).ToArray(), index < pages ? "next" : null, null!)));
    }

    private sealed class AdministrationClient : ServiceBusAdministrationClient
    {
        public Exception? RuntimeError { get; init; }

        public (string Topic, CancellationToken Token) SubscriptionQuery { get; private set; }

        public override AsyncPageable<QueueRuntimeProperties> GetQueuesRuntimePropertiesAsync(
            CancellationToken cancellationToken = default) => RuntimeError is null
                ? Page(ServiceBusModelFactory.QueueRuntimeProperties("billing", 0, 0, 3, 0, 0, 3, 0, default, default, default))
                : throw RuntimeError;

        public override AsyncPageable<QueueProperties> GetQueuesAsync(CancellationToken cancellationToken = default) =>
            Page(ServiceBusModelFactory.QueueProperties(
                name: "billing",
                lockDuration: TimeSpan.FromSeconds(30),
                maxSizeInMegabytes: 1024,
                defaultMessageTimeToLive: TimeSpan.FromDays(1),
                autoDeleteOnIdle: TimeSpan.FromHours(1),
                duplicateDetectionHistoryTimeWindow: TimeSpan.FromMinutes(10),
                maxDeliveryCount: 10,
                userMetadata: ""));

        public override AsyncPageable<SubscriptionRuntimeProperties> GetSubscriptionsRuntimePropertiesAsync(
            string topicName, CancellationToken cancellationToken = default)
        {
            SubscriptionQuery = (topicName, cancellationToken);
            return Page(ServiceBusModelFactory.SubscriptionRuntimeProperties(
                topicName, "billing", 5, 0, 0, 0, 5, default, default, default));
        }

        private static AsyncPageable<T> Page<T>(T record) where T : notnull =>
            AsyncPageable<T>.FromPages([Azure.Page<T>.FromValues([record], null, null!)]);
    }
}
