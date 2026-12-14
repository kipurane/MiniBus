namespace MiniBus.Core.Persistence;

/// <summary>Optional read-only startup check implemented by a persistence session factory.</summary>
public interface IMiniBusSchemaValidator
{
    Task ValidateSchemaAsync(bool outbox, bool sagas, CancellationToken cancellationToken = default);
}
