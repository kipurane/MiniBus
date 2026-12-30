using MiniBus.AzureFunctions.SourceGenerators.Declarations;
using MiniBus.Samples.Billing.FunctionApp;

[assembly: MiniBusSourceGeneratedServiceBusQueueFunction("BillingInput", BillingTopology.InputQueue, BillingTopology.ServiceBusConnectionSetting)]
[assembly: MiniBusSourceGeneratedServiceBusTopicFunction("BillingEvents", BillingTopology.EventsTopic, BillingTopology.BillingSubscription, BillingTopology.ServiceBusConnectionSetting)]
[assembly: MiniBusSourceGeneratedServiceBusQueueFunction("BillingTimeouts", BillingTopology.TimeoutsQueue, BillingTopology.ServiceBusConnectionSetting)]
