using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using MiniBus.AzureFunctions.Processing;

namespace MiniBus.Samples.Billing.FunctionApp;

public sealed class BillingEventsFunction
{
    private readonly MiniBusProcessor _processor;

    public BillingEventsFunction(MiniBusProcessor processor)
    {
        _processor = processor;
    }

    [Function("BillingEvents")]
    public Task Run(
        [ServiceBusTrigger(
            BillingTopology.EventsTopic,
            BillingTopology.BillingSubscription,
            Connection = BillingTopology.ServiceBusConnectionSetting,
            AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions actions,
        CancellationToken cancellationToken)
    {
        return _processor.ProcessAsync(message, actions, cancellationToken);
    }
}
