using System.Reflection;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Core.FunctionMetadata;
using Microsoft.Azure.Functions.Worker.Invocation;
using MiniBus.Samples.Billing.FunctionApp;

namespace MiniBus.AcceptanceTests;

public class BillingTriggerTests
{
    [Fact]
    public void Worker_UsesCompiledMetadataAndDefaultExecutor()
    {
        // Worker SDK generators cannot discover methods emitted by the MiniBus generator.
        var types = typeof(BillingSeedResult).Assembly.GetTypes();
        Assert.DoesNotContain(types, typeof(IFunctionMetadataProvider).IsAssignableFrom);
        Assert.DoesNotContain(types, typeof(IFunctionExecutor).IsAssignableFrom);
    }

    [Fact]
    public void Worker_ExposesOnlyGeneratedManualSettlementInputs()
    {
        var functions = typeof(BillingSeedResult).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods())
            .Where(method => method.IsDefined(typeof(FunctionAttribute)))
            .ToDictionary(method => method.GetCustomAttribute<FunctionAttribute>()!.Name, Trigger);

        Assert.Equal(3, functions.Count);
        Assert.Equal("billing-timeouts", functions["BillingTimeouts"].QueueName);
        Assert.Equal("billing-queue", functions["BillingInput"].QueueName);
        Assert.Equal("domain-events", functions["BillingEvents"].TopicName);
        Assert.Equal("billing", functions["BillingEvents"].SubscriptionName);

        static ServiceBusTriggerAttribute Trigger(MethodInfo method)
        {
            Assert.Equal("MiniBus.AzureFunctions.__Generated", method.DeclaringType!.Namespace);
            var trigger = Assert.Single(method.GetParameters()
                .SelectMany(parameter => parameter.GetCustomAttributes<ServiceBusTriggerAttribute>()));
            Assert.False(trigger.AutoCompleteMessages);
            Assert.Equal("ServiceBus", trigger.Connection);
            return trigger;
        }
    }
}
