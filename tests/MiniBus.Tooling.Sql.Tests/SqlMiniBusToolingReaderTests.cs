using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;
using Xunit;

namespace MiniBus.Tooling.Sql.Tests;

public sealed class SqlMiniBusToolingReaderTests
{
    [Fact]
    public async Task OversizedLimits_FailBeforeOpeningAConnection()
    {
        var reader = new SqlMiniBusToolingReader(new MiniBusSqlToolingOptions
        {
            ConnectionFactory = () => throw new InvalidOperationException("Unexpected connection")
        });
        var filter = new MiniBusToolingQueryFilter { Limit = 501 };
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync(filter));
        await Assert.ThrowsAsync<ArgumentException>(() => ((IMiniBusOutboxToolingReader)reader).ListAsync(filter));
        await Assert.ThrowsAsync<ArgumentException>(() => ((IMiniBusSagaToolingReader)reader).ListAsync(filter));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadAsync(
            new MiniBusTimelineQuery { Limit = 501, MessageId = "id" }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SqlMiniBusToolingReader(new MiniBusSqlToolingOptions { DefaultQueryLimit = 501 }));
    }

    [Fact]
    public void Constructor_RejectsNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => new SqlMiniBusToolingReader(null!));
    }

    [Fact]
    public void Constructor_RejectsNonPositiveDefaultQueryLimit()
    {
        var options = new MiniBusSqlToolingOptions
        {
            ConnectionString = "Server=localhost;Database=MiniBus;",
            DefaultQueryLimit = 0
        };

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => new SqlMiniBusToolingReader(options));

        Assert.Equal(nameof(MiniBusSqlToolingOptions.DefaultQueryLimit), exception.ParamName);
        Assert.Contains("query limit", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Options_CreateConnectionRejectsNullFactoryResult()
    {
        var options = new MiniBusSqlToolingOptions
        {
            ConnectionFactory = () => null!
        };

        var exception = Assert.Throws<InvalidOperationException>(
            options.CreateConnection);

        Assert.Contains("connection factory returned null", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InboxReader_InvalidFilterThrowsArgumentException()
    {
        var reader = CreateReaderWithoutConnection();

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            reader.ListAsync(CreateInvalidFilter()));

        Assert.Equal("filter", exception.ParamName);
    }

    [Fact]
    public async Task OutboxReader_InvalidFilterThrowsArgumentException()
    {
        var reader = CreateReaderWithoutConnection();

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            ((IMiniBusOutboxToolingReader)reader).ListAsync(CreateInvalidFilter()));

        Assert.Equal("filter", exception.ParamName);
    }

    [Fact]
    public async Task SagaReader_InvalidFilterThrowsArgumentException()
    {
        var reader = CreateReaderWithoutConnection();

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            ((IMiniBusSagaToolingReader)reader).ListAsync(CreateInvalidFilter()));

        Assert.Equal("filter", exception.ParamName);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("99")]
    [InlineData("Pending,Claimed")]
    public async Task OutboxReader_InvalidStatusReturnsUnsupportedWithoutOpeningConnection(string status)
    {
        var reader = CreateReaderWithoutConnection();

        var result = await ((IMiniBusOutboxToolingReader)reader).ListAsync(
            new MiniBusToolingQueryFilter { Status = status });

        Assert.False(result.IsSupported);
        Assert.Contains("Pending", result.UnsupportedReason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("99")]
    [InlineData("Active,Completed")]
    public async Task SagaReader_InvalidStatusReturnsUnsupportedWithoutOpeningConnection(string status)
    {
        var reader = CreateReaderWithoutConnection();

        var result = await ((IMiniBusSagaToolingReader)reader).ListAsync(
            new MiniBusToolingQueryFilter { Status = status });

        Assert.False(result.IsSupported);
        Assert.Contains("Active", result.UnsupportedReason, StringComparison.OrdinalIgnoreCase);
    }

    private static SqlMiniBusToolingReader CreateReaderWithoutConnection()
    {
        return new SqlMiniBusToolingReader(new MiniBusSqlToolingOptions
        {
            ConnectionFactory = () => throw new InvalidOperationException("The reader should validate filters before opening a connection.")
        });
    }

    private static MiniBusToolingQueryFilter CreateInvalidFilter()
    {
        return new MiniBusToolingQueryFilter
        {
            FromUtc = new DateTimeOffset(2026, 5, 25, 12, 0, 0, TimeSpan.Zero),
            ToUtc = new DateTimeOffset(2026, 5, 25, 11, 0, 0, TimeSpan.Zero)
        };
    }
}
