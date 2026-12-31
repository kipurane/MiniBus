using Microsoft.Data.SqlClient;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Sagas;
using MiniBus.Persistence.Sql;
using Upgrade.State;

namespace Upgrade.V2;

public sealed record Installment(string Id, int Amount, string? Source) : ICommand;

public sealed class Writer(ISqlMiniBusCommandFactory sql, string schema) : IHandleMessages<Installment>
{
    public async Task Handle(Installment message, MiniBusContext context, CancellationToken cancellationToken)
    {
        await using var command = sql.CreateCommand();
        command.CommandText = $"INSERT INTO [{schema}].Invoices (Id, Amount, Source) VALUES (@id, @amount, @source)";
        command.Parameters.Add(new SqlParameter("@id", message.Id));
        command.Parameters.Add(new SqlParameter("@amount", message.Amount));
        command.Parameters.Add(new SqlParameter("@source", message.Source ?? "legacy"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        if (message.Amount < 4)
            await context.Send(new Installment(message.Id, message.Amount * 2, "mobile"), cancellationToken);
    }
}

public sealed class InvoiceSaga : MiniBusSaga<Balance>, IHandleSagaMessages<Installment>
{
    public override void ConfigureHowToFindSaga(SagaMapper<Balance> mapper) =>
        mapper.StartsWith<Installment>(message => message.Id);

    public Task Handle(Installment message, MiniBusContext context, CancellationToken cancellationToken)
    {
        Data.Total += message.Amount;
        return Task.CompletedTask;
    }
}
