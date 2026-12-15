using MiniBus.Tooling.Sql;
using Xunit;

namespace MiniBus.Tooling.Sql.Tests;

public sealed class SqlToolingTextRedactorTests
{
    [Theory]
    [InlineData("Password=secret")]
    [InlineData("Authorization: Bearer secret")]
    [InlineData("X-Api-Key: secret")]
    [InlineData("X-Functions-Key: secret")]
    [InlineData("Cookie: session=secret")]
    [InlineData("{\"access_token\":\"secret\"}")]
    [InlineData("unknown future format")]
    public void Summary_NeverReturnsFreeText(string error)
    {
        Assert.Equal("SQL_OUTBOX_DISPATCH_FAILED", SqlToolingTextRedactor.Summarize(error));
        Assert.Null(SqlToolingTextRedactor.Summarize(null));
    }
}
