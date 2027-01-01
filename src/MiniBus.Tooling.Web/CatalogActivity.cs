using System.Text.Json;

namespace MiniBus.Tooling.Web;

internal static class CatalogActivity
{
    private sealed record Sample(string Environment, string Endpoint, int Attempts, int Failures, bool IsTruncated);
    private sealed record Snapshot(DateTime StartUtc, DateTime EndUtc, Sample[] Endpoints);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };

    private static bool IsIdentifier(string? value) =>
        value is { Length: > 0 and <= 256 }
        && value.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+' or '/');

    public static async Task<IResult> ReadAsync(IConfiguration configuration, CancellationToken token)
    {
        var path = configuration["MiniBus:Tooling:ActivityFile"];
        if (string.IsNullOrWhiteSpace(path)) return Results.NotFound();

        try
        {
            await using var stream = File.OpenRead(path);
            var data = await JsonSerializer.DeserializeAsync<Snapshot>(stream, Options, token);
            if (data?.Endpoints is not null && data.StartUtc != default && data.StartUtc < data.EndUtc
                && data.EndUtc <= DateTime.UtcNow && data.StartUtc.Kind == DateTimeKind.Utc
                && data.EndUtc.Kind == DateTimeKind.Utc
                && data.Endpoints.All(row => row is not null && IsIdentifier(row.Environment)
                    && IsIdentifier(row.Endpoint) && row.Failures >= 0 && row.Failures <= row.Attempts)
                && data.Endpoints.DistinctBy(row => (row.Environment, row.Endpoint)).Count() == data.Endpoints.Length)
            {
                return Results.Ok(data);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException)
        {
            // Keep the file path and contents private.
        }

        return Results.Problem("Catalog activity unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
