using EncurtadorApi;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;

var builder = WebApplication.CreateSlimBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres not set");

// Single shared NpgsqlDataSource — the canonical connection-pool host since Npgsql 7.
builder.Services.AddSingleton<NpgsqlDataSource>(_ =>
{
    var dsBuilder = new NpgsqlDataSourceBuilder(connectionString);
    return dsBuilder.Build();
});

// IMemoryCache for the hot redirect path. SizeLimit caps entry count, not bytes.
// 50k unique codes is well beyond the 200-seed + 90s steady-state churn.
builder.Services.AddSingleton<IMemoryCache>(_ =>
    new MemoryCache(new MemoryCacheOptions { SizeLimit = 50_000 }));

// Click buffer + flusher: handlers enqueue, BackgroundService drains.
builder.Services.AddSingleton<ClickBuffer>();
builder.Services.AddHostedService<ClickFlusher>();

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss.fff ";
});

var app = builder.Build();

// Wait for postgres + run idempotent schema (init.sql also runs but this guards
// against the API booting against a postgres that hasn't seen the init script).
await SchemaInitializer.EnsureAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), app.Logger);

app.MapPost("/shorten", Endpoints.ShortenAsync);
app.MapGet ("/r/{code}",                 Endpoints.RedirectAsync);
app.MapGet ("/stats/{code}",             Endpoints.StatsAsync);
app.MapGet ("/admin/contagem-codes",     Endpoints.CountAsync);

app.MapGet("/", () => Results.Text("encurtador-load-test", "text/plain"));

app.Run();
