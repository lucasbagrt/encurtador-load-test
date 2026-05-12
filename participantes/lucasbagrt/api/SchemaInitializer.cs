using Npgsql;

namespace EncurtadorApi;

/// <summary>
/// Belt-and-braces schema bootstrap. The compose stack mounts init.sql as a
/// postgres docker-entrypoint, but if the API ever boots against a postgres
/// that already had a volume (or against an external instance), the migration
/// here keeps the tables present.
/// </summary>
public static class SchemaInitializer
{
    private const string Ddl = """
        CREATE TABLE IF NOT EXISTS short_url (
            code        TEXT PRIMARY KEY,
            url         TEXT NOT NULL,
            created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );

        CREATE UNLOGGED TABLE IF NOT EXISTS click (
            code          TEXT NOT NULL,
            referer_host  TEXT,
            ts            TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );

        CREATE INDEX IF NOT EXISTS idx_click_code ON click (code);
        CREATE INDEX IF NOT EXISTS idx_click_code_ts ON click (code, ts DESC);
        """;

    public static async Task EnsureAsync(NpgsqlDataSource ds, ILogger logger)
    {
        const int maxAttempts = 30;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await using var conn = await ds.OpenConnectionAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = Ddl;
                await cmd.ExecuteNonQueryAsync();
                logger.LogInformation("schema ensured on attempt {Attempt}", attempt);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                logger.LogWarning(ex, "schema attempt {Attempt} failed, retrying", attempt);
                await Task.Delay(1000);
            }
        }
    }
}
