namespace MiniBus.Core.Sagas;

public sealed class MissingSagaException : InvalidOperationException
{
    public MissingSagaException(Type sagaType, Type messageType)
        : base($"No matching state for saga '{sagaType.FullName}' while handling '{messageType.FullName}'.")
    {
    }
}
