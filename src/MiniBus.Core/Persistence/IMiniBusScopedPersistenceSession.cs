namespace MiniBus.Core.Persistence;

/// <summary>Optionally binds provider-specific services to a reserved processing session.</summary>
public interface IMiniBusScopedPersistenceSession : IMiniBusPersistenceSession
{
    /// <summary>The processor disposes the binding before commit or when processing fails.</summary>
    IDisposable? BindToScope(IServiceProvider services);
}
