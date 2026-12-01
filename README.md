# Encurtador de URLs — Praxi Load Test Solver

URL shortener built for the [Praxi](https://github.com/Skaldi-Lab) challenge
[**Encurtador de URLs (Load Test)**](https://github.com/lucasbagrt/praxi-encurtador-urls).

Stack: .NET 10 Minimal API + Npgsql + nginx + Postgres 17, packaged in a
docker-compose stack capped at **1.5 vCPU + 768 MB** total across:

| service  | cpus | memory | role            |
|----------|------|--------|-----------------|
| nginx    | 0.15 | 64 M   | LB on `:9999`   |
| api1     | 0.40 | 192 M  | Minimal API     |
| api2     | 0.40 | 192 M  | Minimal API     |
| postgres | 0.50 | 256 M  | DB on `:5432`   |
| **total**| **1.45** | **704 M** | margin ≈ 0.05 vCPU / 64 M |

## Endpoints (served at `http://localhost:9999`)

| Method | Path                         | Response                                                      |
|--------|------------------------------|---------------------------------------------------------------|
| POST   | `/shorten`                   | `201` + `Location: /r/<code>` + `{"code","short_url"}`        |
| GET    | `/r/{code}`                  | `301` redirect to original URL (counts the click + referer)   |
| GET    | `/stats/{code}`              | `{code,url,clicks,last_click_at,top_referers}`                    |
| GET    | `/admin/contagem-codes`      | plain integer (exact `COUNT(*)` of `short_url`)               |

## Run locally

```bash
cd participantes/lucasbagrt
docker compose up -d --build

# wait healthy
until curl -fs http://localhost:9999/admin/contagem-codes; do sleep 1; done

# round-trip smoke test
code=$(curl -s -X POST -H 'Content-Type: application/json' \
    -d '{"url":"https://example.com"}' \
    http://localhost:9999/shorten | jq -r .code)
curl -sI http://localhost:9999/r/$code        # → HTTP/1.1 301; Location: https://example.com
curl -s   http://localhost:9999/stats/$code | jq .
curl -s   http://localhost:9999/admin/contagem-codes   # → 1

docker compose down -v
```

## Run the full scoring suite (k6)

Clone the test-suite repo alongside this one and point its `score.sh` at the
participant directory (needs bash and Docker with Compose >= 2.24; on Windows use
Git Bash or WSL):

```bash
gh repo clone lucasbagrt/praxi-encurtador-urls
cd praxi-encurtador-urls
bash runner/score.sh ../encurtador-load-test/participantes/lucasbagrt
```

Prints the (unofficial, local) score and writes a `praxi-result.json` with
`success / functionality_score / performance_score / failure_reason / metrics`.
The local score does not count for the ranking; see the suite's `INSTRUCOES.md`
("Treino local") for the parameters and the official-evaluation differences.

## Architecture notes

- **Redirect hot path**: `GET /r/{code}` is 60 % of incoming traffic. We hit
  `IMemoryCache` (50 k entries) for the `code → url` lookup, falling back to
  Postgres only on cache miss. The click write is enqueued into a
  `ConcurrentQueue` and batched out every 100 ms via Npgsql's binary `COPY`
  — the request returns 301 without ever waiting on a DB round-trip.
- **`/admin/contagem-codes`**: returns exact `SELECT COUNT(*) FROM short_url`,
  no caching. The scorer's data-drift gate halves both scores if this disagrees
  with the POST count by more than 0.5 %.
- **`click` table is `UNLOGGED`**: analytics don't need crash durability; we
  skip the WAL write to keep the 0.5 vCPU Postgres budget happy under burst.
- **nginx upstream is `least_conn` with `keepalive 64`**: balances burst load
  evenly across the two API instances without sticky-session penalties.
