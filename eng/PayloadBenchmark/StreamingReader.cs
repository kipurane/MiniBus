using System.Text.Json;

namespace MiniBus.PayloadBenchmark;

internal static class StreamingReader
{
    public static async Task<string[]> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        await using (stream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = await JsonSerializer.DeserializeAsync<string[]>(stream, JsonSerializerOptions.Web, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return values ?? throw new JsonException("Expected an array.");
        }
    }
}
