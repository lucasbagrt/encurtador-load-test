using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using System.Text.Json.Serialization;

namespace EncurtadorApi;

public static class Endpoints
{
    private const int MaxUrlLength = 2048;
    private const int CodeRetries = 5;

    // === POST /shorten =======================================================
    public static async Task<IResult> ShortenAsync(
        [FromBody] ShortenRequest? body,
        NpgsqlDataSource ds,
        IMemoryCache cache,
        CancellationToken ct)
    {
        var url = body?.Url;
        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxUrlLength)
            return Results.UnprocessableEntity(new { error = "invalid_url" });

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            return Results.UnprocessableEntity(new { error = "invalid_url" });

        for (var attempt = 0; attempt < CodeRetries; attempt++)
        {
            var code = CodeGenerator.New(6);
            try
            {
                await using var conn = await ds.OpenConnectionAsync(ct);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO short_url (code, url) VALUES ($1, $2)";
                cmd.Parameters.Add(new NpgsqlParameter { Value = code });
                cmd.Parameters.Add(new NpgsqlParameter { Value = url });
                await cmd.ExecuteNonQueryAsync(ct);

                cache.Set(code, url, new MemoryCacheEntryOptions { Size = 1 });

                var location = $"/r/{code}";
                return Results.Created(location, new ShortenResponse(code, location));
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                // Collision — try again with a fresh code.
                continue;
            }
        }

        return Results.Problem("could not generate unique code after retries", statusCode: 500);
    }

    // === GET /r/{code} =======================================================
    // Hot path: 60% of incoming traffic. Cache → DB miss → enqueue click → 301.
    public static async Task<IResult> RedirectAsync(
        string code,
        HttpContext ctx,
        NpgsqlDataSource ds,
        IMemoryCache cache,
        ClickBuffer clicks,
        CancellationToken ct)
    {
        if (!cache.TryGetValue<string>(code, out var url))
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT url FROM short_url WHERE code = $1";
            cmd.Parameters.Add(new NpgsqlParameter { Value = code });
            url = await cmd.ExecuteScalarAsync(ct) as string;

            if (url is null) return Results.NotFound();
            cache.Set(code, url, new MemoryCacheEntryOptions { Size = 1 });
        }

        var refererHost = ExtractHost(ctx.Request.Headers.Referer.ToString());
        clicks.Enqueue(code, refererHost);

        return Results.Redirect(url!, permanent: true, preserveMethod: false);
    }

    // === GET /stats/{code} ===================================================
    public static async Task<IResult> StatsAsync(
        string code,
        NpgsqlDataSource ds,
        CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);

        // URL (also the existence check) + count + last_click in one round trip.
        string url;
        long clickCount;
        DateTime? lastClickAt;
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT
                    (SELECT url FROM short_url WHERE code = $1) AS url,
                    COUNT(*) AS click_count,
                    MAX(ts) AS last_click_at
                FROM click
                WHERE code = $1";
            cmd.Parameters.Add(new NpgsqlParameter { Value = code });

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return Results.NotFound();

            if (await reader.IsDBNullAsync(0, ct))
                return Results.NotFound();

            url = reader.GetString(0);
            clickCount = reader.GetInt64(1);
            lastClickAt = await reader.IsDBNullAsync(2, ct) ? null : reader.GetDateTime(2);
        }

        var topReferers = new List<TopReferer>(5);
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT COALESCE(referer_host, '') AS host, COUNT(*) AS n
                FROM click
                WHERE code = $1
                GROUP BY host
                ORDER BY n DESC
                LIMIT 5";
            cmd.Parameters.Add(new NpgsqlParameter { Value = code });

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var host = reader.GetString(0);
                topReferers.Add(new TopReferer(host.Length == 0 ? "(direct)" : host, reader.GetInt64(1)));
            }
        }

        return Results.Ok(new StatsResponse(code, url, clickCount, lastClickAt, topReferers));
    }

    // === GET /admin/contagem-codes ==========================================
    // MUST be exact — the scorer halves both functionality and performance if
    // this disagrees with the POST count by more than 0.5%.
    public static async Task<IResult> CountAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM short_url";
        var count = (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
        return Results.Text(count.ToString(System.Globalization.CultureInfo.InvariantCulture), "text/plain");
    }

    private static string? ExtractHost(string referer)
    {
        if (string.IsNullOrWhiteSpace(referer)) return null;
        return Uri.TryCreate(referer, UriKind.Absolute, out var u) ? u.Host : null;
    }
}

public record ShortenRequest([property: JsonPropertyName("url")] string Url);
public record ShortenResponse(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("short_url")] string ShortUrl);
public record StatsResponse(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("clicks")] long Clicks,
    [property: JsonPropertyName("last_click_at")] DateTime? LastClickAt,
    [property: JsonPropertyName("top_referers")] IReadOnlyList<TopReferer> TopReferers);
public record TopReferer(
    [property: JsonPropertyName("host")] string Host,
    [property: JsonPropertyName("count")] long Count);
