using System.Text.Json;
using MiniBus.PayloadBenchmark;
using Xunit;

namespace MiniBus.Persistence.AzureStorage.Tests;

public sealed class StreamingReaderTests
{
    [Fact]
    public async Task ReadAsync_DisposesAfterSuccessFailureAndCancellation()
    {
        var success = new MemoryStream("""["ok"]"""u8.ToArray());
        Assert.Equal("ok", Assert.Single(await StreamingReader.ReadAsync(success, CancellationToken.None)));
        Assert.False(success.CanRead);

        var malformed = new MemoryStream("["u8.ToArray());
        await Assert.ThrowsAsync<JsonException>(() => StreamingReader.ReadAsync(malformed, CancellationToken.None));
        Assert.False(malformed.CanRead);

        var cancelled = new MemoryStream("[]"u8.ToArray());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StreamingReader.ReadAsync(cancelled, new CancellationToken(canceled: true)));
        Assert.False(cancelled.CanRead);
    }
}
