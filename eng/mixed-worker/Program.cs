using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.Core.FunctionMetadata;
using Microsoft.Azure.Functions.Worker.Invocation;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureFunctions.SourceGenerators.Declarations;

[assembly: MiniBusSourceGeneratedServiceBusQueueFunction("Commands", "orders", "Bus", IsSessionsEnabled = true)]
[assembly: MiniBusSourceGeneratedServiceBusTopicFunction("Events", "events", "orders", "Bus", IsSessionsEnabled = true)]

using var app = FunctionsApplication.CreateBuilder(args).Build();
var manager = app.Services.GetRequiredService<IFunctionMetadataManager>();
var entries = await manager.GetFunctionMetadataAsync(AppContext.BaseDirectory);
if (!entries.Select(entry => entry.Name).Order().SequenceEqual(["Commands", "Events", "Timeouts"])
    || app.Services.GetRequiredService<IFunctionExecutor>().GetType().Assembly == typeof(Manual).Assembly)
{
    throw new InvalidOperationException("Mixed worker discovery or executor configuration failed.");
}

public sealed class Manual(MiniBusProcessor processor)
{
    [Function("Timeouts")]
    public Task Run(
        [ServiceBusTrigger("timeouts", Connection = "Bus", IsSessionsEnabled = true, AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message, ServiceBusMessageActions actions, CancellationToken token)
        => processor.ProcessAsync(message, actions, token);
}
