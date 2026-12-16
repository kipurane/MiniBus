using Azure;
using Azure.Core.Pipeline;
using Azure.Messaging.ServiceBus.Administration;

namespace MiniBus.Tooling.AzureServiceBus.Tests;

public sealed class InventoryResponseTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task List_PreservesIndividualCountPresenceAcrossEntries(bool queues)
    {
        using var transport = new HttpClientTransport(new Feed(queues ? "QueueDescription" : "SubscriptionDescription"));
        var client = new ServiceBusAdministrationClient("test.servicebus.windows.net",
            new AzureNamedKeyCredential("test", "test"), new ServiceBusAdministrationClientOptions { Transport = transport });
        var reader = new AzureServiceBusInventoryReader(client);

        var results = queues ? await reader.ListQueuesAsync() : await reader.ListSubscriptionsAsync("orders");

        Assert.Equal(["billing", "inventory", "shipping"], results.Select(entity => entity.Name));
        Assert.Equal(new long?[] { 0, null, null }, results.Select(entity => entity.ActiveMessageCount));
        Assert.Equal(new long?[] { null, 2, null }, results.Select(entity => entity.DeadLetterMessageCount));
    }

    private sealed class Feed(string description) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string Entry(string name, string? counts)
            {
                var details = counts is null ? "" : $"<CountDetails>{counts}</CountDetails>";
                return $"""
                <entry><title type="text">{name}</title><content type="application/xml">
                <{description} xmlns="http://schemas.microsoft.com/netservices/2010/10/servicebus/connect"
                    xmlns:d="http://schemas.microsoft.com/netservices/2011/06/servicebus">
                <MessageCount>0</MessageCount>{details}
                </{description}></content></entry>
                """;
            }

            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent($"""
                    <feed xmlns="http://www.w3.org/2005/Atom">
                    {Entry("billing", "<d:ActiveMessageCount>0</d:ActiveMessageCount>")}
                    {Entry("inventory", "<d:DeadLetterMessageCount>2</d:DeadLetterMessageCount>")}
                    {Entry("shipping", null)}
                    </feed>
                    """, System.Text.Encoding.UTF8, "application/atom+xml")
            });
        }
    }
}
