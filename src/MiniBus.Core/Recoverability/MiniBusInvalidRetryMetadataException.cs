namespace MiniBus.Core.Recoverability;

public sealed class MiniBusInvalidRetryMetadataException(string headerName)
    : Exception($"MiniBus retry header '{headerName}' must be a nonnegative Int32."), IMiniBusPermanentFailure;
