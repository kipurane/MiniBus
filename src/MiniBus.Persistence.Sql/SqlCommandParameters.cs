using System.Data.Common;

namespace MiniBus.Persistence.Sql;

internal static class SqlCommandParameters
{
    internal static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
