namespace MiniBus.Core.Persistence;

public sealed class MiniBusOutboxOperationCollector
{
    private readonly List<MiniBusOutboxOperation> _operations = new();
    private readonly IMiniBusPersistenceSession? _session;

    public MiniBusOutboxOperationCollector() { }

    public MiniBusOutboxOperationCollector(IMiniBusPersistenceSession session)
    {
        _session = session;
    }

    public IReadOnlyList<MiniBusOutboxOperation> Operations => _operations;

    public void Add(MiniBusOutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _operations.Add(_session?.Capture(operation) ?? operation);
    }
}
