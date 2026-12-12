namespace MiniBus.Core.Recoverability;

/// <summary>Marks an exception that should bypass immediate and delayed retries.</summary>
public interface IMiniBusPermanentFailure
{
}
