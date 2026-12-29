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

    [Fact]
    public async Task ReadAsync_CancellationDuringCachedReadPropagatesAndDisposesStream()
    {
        using var cancellation = new CancellationTokenSource();
        var stream = new CachedJsonStream(cancellation);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StreamingReader.ReadAsync(stream, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.False(stream.CanRead);
    }

    private sealed class CachedJsonStream(CancellationTokenSource cancellation)
        : MemoryStream("""["ok"]"""u8.ToArray())
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Cached bytes remain available even when cancellation arrives during the read.
            var count = Read(buffer.Span);
            if (count > 0)
            {
                cancellation.Cancel();
            }
            return ValueTask.FromResult(count);
        }
    }
}
