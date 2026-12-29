using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Persistence.Sql;
using BillingHost = MiniBus.Samples.Billing.FunctionApp.Program;

namespace MiniBus.AcceptanceTests;

public sealed class BillingHostingTests
{
    [Theory]
    [InlineData("billing", null, null, null)]
    [InlineData("billing", "false", "false", "Server=unused")]
    [InlineData("billing", null, "invalid", "Server=unused")]
    [InlineData(null, "true", "false", null)]
    [InlineData(null, "true", "true", " ")]
    [InlineData("billing", null, "true", null)]
    public void ConfigureServices_RejectsUnsafeState(string? site, string? required, string? enabled, string? sql)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Configure(site, required, enabled, sql));
        Assert.Contains(site is null ? "BillingRequireSharedState=true" : "WEBSITE_SITE_NAME", error.Message);
        if (site is not null)
        {
            Assert.Contains("even when BillingRequireSharedState=false", error.Message);
        }

        Assert.Contains("BillingSqlEnabled=true", error.Message);
        Assert.Contains("explicit BillingSql connection string", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("yes")]
    public void ConfigureServices_RejectsInvalidRequirement(string required)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Configure(null, required, null, null));
        Assert.Contains("BillingRequireSharedState", error.Message);
    }

    [Theory]
    [InlineData(null, null, null, null, typeof(InMemorySagaPersistence))]
    [InlineData(" ", "false", "false", null, typeof(InMemorySagaPersistence))]
    [InlineData("billing", null, "true", "Server=unused", typeof(SqlSagaPersistence))]
    [InlineData(null, "true", "true", "Server=unused", typeof(SqlSagaPersistence))]
    public void ConfigureServices_SelectsSagaStoreAndDispatchMode(
        string? site, string? required, string? enabled, string? sql, Type store)
    {
        using var provider = Configure(site, required, enabled, sql).BuildServiceProvider();
        Assert.IsType(store, provider.GetRequiredService<ISagaPersistence>());
        var options = provider.GetRequiredService<MiniBusProcessorOptions>();
        Assert.True(options.EnableSagas);
        Assert.Equal(store == typeof(SqlSagaPersistence),
            provider.GetService<IMiniBusPersistenceSessionFactory>() is not null && options.Persistence.EnableOutbox);
    }

    [Theory]
    [InlineData(null, "broker.servicebus.windows.net")]
    [InlineData(" ", "broker.servicebus.windows.net")]
    [InlineData("Endpoint=sb://other.servicebus.windows.net/;SharedAccessKeyName=test;SharedAccessKey=unused", "other.servicebus.windows.net")]
    [InlineData("invalid", null)]
    public async Task ConfigureServices_PrefersExplicitConnection(string? connection, string? expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ServiceBus"] = connection,
            ["ServiceBus:fullyQualifiedNamespace"] = "broker.servicebus.windows.net"
        }).Build();
        await using var provider = BillingHost.ConfigureServices(new ServiceCollection(), configuration).BuildServiceProvider();
        if (expected is null)
        {
            Assert.Throws<FormatException>(() => provider.GetRequiredService<ServiceBusClient>());
            return;
        }

        Assert.Equal(expected, provider.GetRequiredService<ServiceBusClient>().FullyQualifiedNamespace);
    }

    [Fact]
    public async Task ConfigureServices_RejectsMissingServiceBusSettings()
    {
        var configuration = new ConfigurationBuilder().Build();
        await using var provider = BillingHost.ConfigureServices(new ServiceCollection(), configuration).BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ServiceBusClient>());
        Assert.Contains("ServiceBus", error.Message);
    }

    private static IServiceCollection Configure(string? site, string? required, string? enabled, string? sql)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WEBSITE_SITE_NAME"] = site,
            ["BillingRequireSharedState"] = required,
            ["BillingSqlEnabled"] = enabled,
            ["BillingSql"] = sql,
            ["MSSQL_SA_PASSWORD"] = "unused"
        }).Build();

        return BillingHost.ConfigureServices(new ServiceCollection(), configuration);
    }
}
