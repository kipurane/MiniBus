using System.Collections.ObjectModel;
using System.Globalization;
using Azure.Messaging.ServiceBus;

namespace MiniBus.AzureServiceBus.TransportMessageMapping;

public static class AzureServiceBusHeaderMapper
{
    public static void ApplyHeaders(ServiceBusMessage message, IReadOnlyDictionary<string, string> headers)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(headers);

        foreach (var header in headers)
        {
            if (header.Key == MiniBusHeaderNames.SessionId)
            {
                Core.Headers.MiniBusHeaderNames.ValidateSessionId(header.Value);
                message.SessionId = header.Value;
            }

            message.ApplicationProperties[header.Key] = header.Value;
        }
    }

    public static IReadOnlyDictionary<string, string> ReadHeaders(ServiceBusReceivedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var headers = ConvertProperties(message.ApplicationProperties);
        ApplyReceivedSession(message, headers);
        return new ReadOnlyDictionary<string, string>(headers);
    }

    internal static void ApplyReceivedSession(ServiceBusReceivedMessage message, Dictionary<string, string> headers)
    {
        if (message.SessionId is { } sessionId)
        {
            headers[MiniBusHeaderNames.SessionId] = sessionId;
        }
        else
        {
            headers.Remove(MiniBusHeaderNames.SessionId);
        }
    }

    public static IReadOnlyDictionary<string, string> ReadHeaders(IReadOnlyDictionary<string, object> applicationProperties)
    {
        return new ReadOnlyDictionary<string, string>(ConvertProperties(applicationProperties));
    }

    private static Dictionary<string, string> ConvertProperties(IReadOnlyDictionary<string, object> applicationProperties)
    {
        ArgumentNullException.ThrowIfNull(applicationProperties);

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var property in applicationProperties)
        {
            if (TryConvertToHeaderValue(property.Value, out var value))
            {
                headers[property.Key] = value;
            }
        }

        return headers;
    }

    private static bool TryConvertToHeaderValue(object? value, out string headerValue)
    {
        switch (value)
        {
            case null:
                headerValue = string.Empty;
                return true;
            case string stringValue:
                headerValue = stringValue;
                return true;
            case IFormattable formattable:
                headerValue = formattable.ToString(null, CultureInfo.InvariantCulture);
                return true;
            case bool boolValue:
                headerValue = boolValue.ToString(CultureInfo.InvariantCulture);
                return true;
            default:
                headerValue = value.ToString() ?? string.Empty;
                return true;
        }
    }
}
