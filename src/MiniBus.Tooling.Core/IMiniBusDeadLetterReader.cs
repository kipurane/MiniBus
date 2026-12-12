namespace MiniBus.Tooling.Core;

public interface IMiniBusDeadLetterReader
{
    /// <summary>Peeks a queue, or a subscription when its parent topic is supplied.</summary>
    Task<IReadOnlyList<MiniBusDeadLetterMessage>> PeekAsync(
        string entityName, string? topic, int limit, CancellationToken cancellationToken = default);
}
