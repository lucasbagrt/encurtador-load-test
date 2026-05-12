using System.Collections.Concurrent;
using Npgsql;
using NpgsqlTypes;

namespace EncurtadorApi;

/// <summary>
/// In-memory click queue. Handlers Enqueue and return; the
/// <see cref="ClickFlusher"/> drains it every 100 ms via Npgsql's binary COPY
/// so the GET /r/{code} hot path never blocks on a DB round trip.
/// </summary>
public sealed class ClickBuffer
{
    public readonly record struct Entry(string Code, string? RefererHost);

    // Bounded just to keep memory from running away under sustained back-pressure.
    private const int Capacity = 50_000;

    private readonly ConcurrentQueue<Entry> _queue = new();
    private int _count;

    public void Enqueue(string code, string? refererHost)
    {
        if (Volatile.Read(ref _count) >= Capacity) return; // drop on overflow
        _queue.Enqueue(new Entry(code, refererHost));
        Interlocked.Increment(ref _count);
    }

    /// <summary>Drains up to <paramref name="max"/> entries into the provided list.</summary>
    public int DrainInto(List<Entry> sink, int max)
    {
        var drained = 0;
        while (drained < max && _queue.TryDequeue(out var e))
        {
            sink.Add(e);
            drained++;
        }
        Interlocked.Add(ref _count, -drained);
        return drained;
    }
}

public sealed class ClickFlusher(
    ClickBuffer buffer,
    NpgsqlDataSource dataSource,
    ILogger<ClickFlusher> logger) : BackgroundService
{
    private const int BatchSize = 5_000;
    private const int FlushIntervalMs = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sink = new List<ClickBuffer.Entry>(BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            sink.Clear();
            buffer.DrainInto(sink, BatchSize);

            if (sink.Count > 0)
            {
                try
                {
                    await FlushAsync(sink, stoppingToken);
                }
                catch (Exception ex)
                {
                    // Don't crash the flusher loop on transient DB errors — the
                    // buffer will keep accumulating and we'll retry next tick.
                    logger.LogWarning(ex, "click flush failed, {Count} entries dropped", sink.Count);
                }
            }

            try
            {
                await Task.Delay(FlushIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        // Final drain on graceful shutdown.
        sink.Clear();
        buffer.DrainInto(sink, BatchSize);
        if (sink.Count > 0)
        {
            try { await FlushAsync(sink, CancellationToken.None); }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "final click flush failed, {Count} entries dropped", sink.Count);
            }
        }
    }

    private async Task FlushAsync(List<ClickBuffer.Entry> entries, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var writer = await conn.BeginBinaryImportAsync(
            "COPY click (code, referer_host) FROM STDIN (FORMAT BINARY)", ct);

        foreach (var e in entries)
        {
            await writer.StartRowAsync(ct);
            await writer.WriteAsync(e.Code, NpgsqlDbType.Text, ct);
            if (e.RefererHost is null)
                await writer.WriteNullAsync(ct);
            else
                await writer.WriteAsync(e.RefererHost, NpgsqlDbType.Text, ct);
        }

        await writer.CompleteAsync(ct);
    }
}
