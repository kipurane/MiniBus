using MiniBus.Core.Sagas;

namespace Upgrade.State;

public sealed class Balance : ISagaData
{
    public Guid Id { get; set; }
    public string CorrelationId { get; set; } = "";
    public bool IsCompleted { get; set; }
    public int Total { get; set; }
}
