using System.Net.Http;
using System.Net.Sockets;
using Azure;
using Azure.Messaging.ServiceBus;

namespace MiniBus.Tooling.AzureServiceBus;

public static class ServiceBusInspectionDiagnostics
{
    internal static bool IsUnsupported(Exception exception) =>
        exception is NotSupportedException or RequestFailedException { Status: 405 or 501 }
        || exception is ServiceBusException { InnerException: RequestFailedException { Status: 405 or 501 } };

    public static string Describe(Exception exception) => exception switch
    {
        _ when IsUnsupported(exception) => "This Service Bus operation is unavailable.",
        ServiceBusException { Reason: ServiceBusFailureReason.ServiceBusy }
            or RequestFailedException { Status: 429 } => "Service Bus is busy. Try again later.",
        ServiceBusException { InnerException: RequestFailedException failure }
            when failure.Status is 0 or 401 or 403 or 404 or 408 or 429 or 502 or 503 or 504 => Describe(failure),
        UnauthorizedAccessException or RequestFailedException { Status: 401 or 403 } =>
            "Service Bus access was denied. Check the permissions for this command.",
        ServiceBusException { Reason: ServiceBusFailureReason.MessagingEntityNotFound }
            or RequestFailedException { Status: 404 } => "The Service Bus entity was not found.",
        ServiceBusException { Reason: ServiceBusFailureReason.MessagingEntityDisabled } =>
            "The Service Bus entity is disabled.",
        ServiceBusException { Reason: ServiceBusFailureReason.ServiceCommunicationProblem or ServiceBusFailureReason.ServiceTimeout }
            or HttpRequestException or SocketException or TimeoutException
            or RequestFailedException { Status: 0 or 408 or 502 or 503 or 504 } =>
            "Could not reach Service Bus. Check the endpoint and connectivity.",
        ArgumentException or FormatException => "The Service Bus configuration or entity name is invalid.",
        _ => "Service Bus inspection failed."
    };
}
