using System.Data.Common;

namespace MiniBus.Persistence.Sql;

/// <summary>Creates commands for the current SQL processing attempt.</summary>
public interface ISqlMiniBusCommandFactory
{
    /// <summary>Dispose the command after use. The connection and transaction belong to the session owner.</summary>
    /// <exception cref="InvalidOperationException">No SQL processing transaction is active.</exception>
    DbCommand CreateCommand();
}

internal sealed class SqlMiniBusCommandFactory : ISqlMiniBusCommandFactory
{
    private DbTransaction? _transaction;

    internal IDisposable Bind(DbTransaction transaction)
    {
        if (_transaction is not null)
        {
            throw new InvalidOperationException("The scope already has an active MiniBus SQL transaction.");
        }

        _transaction = transaction;
        return new Binding(this);
    }

    public DbCommand CreateCommand()
    {
        var connection = _transaction?.Connection
            ?? throw new InvalidOperationException("A MiniBus SQL processing transaction is required.");
        var command = connection.CreateCommand();
        command.Transaction = _transaction;
        return command;
    }

    private sealed class Binding(SqlMiniBusCommandFactory factory) : IDisposable
    {
        public void Dispose() => factory._transaction = null;
    }
}
