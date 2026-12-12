using MiniBus.Core.Recoverability;

namespace MiniBus.AzureFunctions.Processing;

public sealed class MiniBusMessageTypeResolutionException : InvalidOperationException, IMiniBusPermanentFailure
{
    public MiniBusMessageTypeResolutionException(string message)
        : base(message)
    {
    }

    public MiniBusMessageTypeResolutionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
