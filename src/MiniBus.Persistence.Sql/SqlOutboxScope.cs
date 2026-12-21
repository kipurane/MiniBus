using System.Data.Common;
using static MiniBus.Persistence.Sql.SqlCommandParameters;

namespace MiniBus.Persistence.Sql;

internal sealed class SqlOutboxScope
{
    private readonly int _leaseSeconds;

    public SqlOutboxScope(MiniBusSqlPersistenceOptions options)
    {
        if (options.OutboxClaimLeaseDuration <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("MiniBus SQL outbox claim lease duration must be greater than zero.");
        }

        _leaseSeconds = (int)Math.Ceiling(options.OutboxClaimLeaseDuration.TotalSeconds);
        Endpoint = options.DispatcherEndpointName;
        if (Endpoint is not null && (string.IsNullOrWhiteSpace(Endpoint) || Endpoint.Length > 200))
        {
            throw new InvalidOperationException("DispatcherEndpointName must be nonblank and fit in nvarchar(200).");
        }
    }

    public string? Endpoint { get; }

    public string Bind(DbCommand command)
    {
        AddParameter(command, "@ClaimLeaseSeconds", _leaseSeconds);
        var endpointFilter = string.Empty;
        if (Endpoint is not null)
        {
            // SQL equality pads trailing spaces even with a binary collation.
            endpointFilter = """
                AND EndpointName COLLATE Latin1_General_100_BIN2 = @EndpointName
                AND DATALENGTH(EndpointName) = DATALENGTH(@EndpointName)
                """;
            AddParameter(command, "@EndpointName", Endpoint);
        }

        return endpointFilter;
    }
}
