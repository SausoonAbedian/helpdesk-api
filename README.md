# helpdesk-api

A small REST API for helpdesk tickets: ASP.NET Core minimal APIs on .NET 10, SQL Server and Dapper.
The point is HTTP behaviour done carefully, not features: ProblemDetails errors, `ETag`/`If-Match`
concurrency, an idempotent `POST`, keyset pagination and an OpenAPI document. Each of those has a
script that shows it working, and the outputs from a real run are committed in [`evidence/`](evidence/).

This is a personal portfolio project, not used in production. There is no auth, no front end and no
automated test suite.

## What this proves

- **Errors are a contract.** Every error, from a validation failure to an unhandled exception, is RFC 9457
  `application/problem+json` with a `traceId`. [`evidence/bad-requests.txt`](evidence/bad-requests.txt): 8 different bad requests, 8 ProblemDetails.
- **No lost updates, no duplicate tickets.** `PUT`/`DELETE` need `If-Match` with an `ETag` taken from a SQL
  Server `rowversion` (428 without it, 412 if stale). `POST` accepts an `Idempotency-Key` that is stored in
  the database in the same transaction as the ticket, so it holds under a race and across a restart.
- **Paging that holds up under writes.** Keyset pagination on `(created_at, id)`: 101 pages walked while
  tickets were inserted, 0 duplicates, 0 missed; 7 logical reads for a deep page against 99 with OFFSET.

## Key decision

Keyset (cursor) pagination instead of `OFFSET`. Full reasoning, including who should use OFFSET
instead, is in [`docs/adr-001-keyset-vs-offset.md`](docs/adr-001-keyset-vs-offset.md). The same file has a
second, shorter decision: minimal APIs instead of controllers.

Every status code the API returns, and why (including 400 versus 422), is in
[`docs/status-codes.md`](docs/status-codes.md).

## Run it

You need Docker Desktop (Linux containers) with about 6 GB of memory for SQL Server. Nothing else is
needed to run the API. The demo scripts run in Windows PowerShell 5.1 or PowerShell 7.

```
docker compose up -d
```

SQL Server starts and becomes healthy, then the API starts and applies [`sql/001_schema.sql`](sql/001_schema.sql)
itself (it retries until SQL Server accepts connections). On my machine a clean start took about
9 seconds after the images were built.

- API: `http://localhost:5001`
- Health: `http://localhost:5001/health`
- OpenAPI UI (Scalar): `http://localhost:5001/docs`
- OpenAPI document: `http://localhost:5001/openapi/v1.json`
- SQL Server: `127.0.0.1,14330`, login `sa` / `Helpdesk_Dev_Pass1`. This is a throwaway dev password for a
  local container, not a secret. Host port 14330 is used so it does not clash with a local SQL Server on 1433.

Short on time? Read [`evidence/`](evidence/) and [`docs/status-codes.md`](docs/status-codes.md) instead of running anything.

### Try it (about 10 minutes)

[`http/helpdesk.http`](http/helpdesk.http) has one call per endpoint (VS Code REST Client, Rider or Visual Studio).

1. **Create and read.** `POST /tickets` with a title: 201, `Location` and `ETag`. `GET /tickets/{id}` returns the same `ETag`.
2. **Error shape.** Start with the fault override so the forced-500 case exists, then run the script:
   ```
   docker compose -f docker-compose.yml -f docker-compose.fault.yml up -d
   powershell -ExecutionPolicy Bypass -File scripts/bad-requests.ps1
   ```
   8 lines, each a 4xx or 5xx with `application/problem+json`.
3. **Concurrency.** `scripts/concurrent-update.ps1`: two clients read the same ticket and both `PUT`. First 200, second 412; a `PUT` without `If-Match` gets 428.
4. **Idempotency.** `scripts/idempotency-race.ps1` sends two identical `POST`s with the same key at the same moment: one row, same ticket id in both responses. The same key with a different body gets 422. `scripts/idempotency-restart.ps1` restarts the API container between two calls and gets the identical response back.
5. **Pagination.** `scripts/seed-10k.ps1` inserts 10,000 tickets in one set-based statement with only 100 distinct `created_at` values, so about 100 rows tie on each timestamp and the `id` tie-break is really tested. Then `GET /tickets?limit=20` and follow `nextCursor`. `scripts/walk.ps1` walks every page while inserting tickets and checks for duplicates and gaps.

Each script prints its result, saves it to `evidence/`, and exits non-zero if the check fails.
The SQL checks run `sqlcmd` inside the SQL Server container, so no local `sqlcmd` install is needed.

### Run without Docker for the API

With the .NET 10 SDK and the SQL Server container running (`docker compose up -d sql`):

```
dotnet run --project src/HelpdeskApi
```

It listens on `http://localhost:5001` and connects to `127.0.0.1,14330`.

### Stop and clean up

```
docker compose down -v
```

`-v` also removes the SQL Server data volume, so the next start is clean.

## Where to look

| Path | What it is |
|---|---|
| [`src/HelpdeskApi/Program.cs`](src/HelpdeskApi/Program.cs) | Start-up: ProblemDetails, exception handler, OpenAPI, schema runner, routes |
| [`src/HelpdeskApi/Tickets/TicketEndpoints.cs`](src/HelpdeskApi/Tickets/TicketEndpoints.cs) | The whole API surface: validation, `If-Match`, idempotency, paging |
| [`src/HelpdeskApi/Idempotency/IdempotentCreate.cs`](src/HelpdeskApi/Idempotency/IdempotentCreate.cs) | Ticket and key in one transaction; a duplicate-key error means "replay the winner" |
| [`src/HelpdeskApi/Data/TicketRepository.cs`](src/HelpdeskApi/Data/TicketRepository.cs) | Plain parameterised SQL through Dapper, including the keyset query |
| [`src/HelpdeskApi/Paging/Cursor.cs`](src/HelpdeskApi/Paging/Cursor.cs) | The opaque cursor: `(created_at, id)` as base64url |
| [`sql/001_schema.sql`](sql/001_schema.sql) | `rowversion`, the `(created_at, id)` index, the idempotency table |
| [`scripts/`](scripts/) | The demo scripts above |
| [`evidence/`](evidence/) | Committed script outputs from a real run |

## Trade-off

Keyset pagination is stable while rows are inserted and its cost does not grow with page depth, but
you cannot jump to page 50, there is no total count, and the sort key must be unique (hence `id` as a
tie-break). See the ADR for the numbers and for when OFFSET is the better choice.

One bug worth recording: the first version passed the cursor timestamp as a plain `DateTime`, which
Dapper sends as SQL `datetime`. That type cannot hold `DateTime.MinValue` (the first page failed with
an overflow) and rounds to about 3 ms, which would make a cursor on a `datetime2(3)` column imprecise.
The parameter is now sent explicitly as `datetime2`.

## What is deliberately not here

- Authentication and authorisation
- An automated test suite (the scripts are demonstrations with pass/fail exit codes, not a test suite)
- A front end
- `PATCH`: `PUT` replaces the whole ticket, which keeps the `If-Match` story simple
- Expiry of old idempotency keys (a real system would delete keys after, say, 24 hours)
- Rate limiting, caching, multi-tenant data

## Done checklist

- [x] ProblemDetails for every error: [`evidence/bad-requests.txt`](evidence/bad-requests.txt)
- [x] `ETag`/`If-Match`, 428 and 412: [`evidence/concurrent-update.txt`](evidence/concurrent-update.txt)
- [x] Idempotent `POST` under a race: [`evidence/idempotency-race.txt`](evidence/idempotency-race.txt)
- [x] Idempotent `POST` across an API restart: [`evidence/idempotency-restart.txt`](evidence/idempotency-restart.txt)
- [x] 10,000-row seed with tied timestamps: [`evidence/seed-10k.txt`](evidence/seed-10k.txt)
- [x] Keyset walk under inserts, plus keyset versus OFFSET reads: [`evidence/walk.txt`](evidence/walk.txt)
- [x] Every status code documented: [`docs/status-codes.md`](docs/status-codes.md)
- [x] Decision record: [`docs/adr-001-keyset-vs-offset.md`](docs/adr-001-keyset-vs-offset.md)
- [x] OpenAPI document and UI at `/openapi/v1.json` and `/docs`

## Versions used

Windows 11, Docker Desktop (Docker 29.9.2), .NET 10, SQL Server 2022 Developer (`mcr.microsoft.com/mssql/server:2022-latest`),
Dapper 2.1, Microsoft.Data.SqlClient 8.0, Scalar.AspNetCore 3.4. macOS and Linux are untested. SQL Server
images are x86-64 only, so this does not run natively on ARM machines.

## Troubleshooting

- **The API starts before SQL Server is ready.** It retries for about a minute; check `docker compose ps` for a healthy `sql`.
- **Port 5001 or 14330 is in use.** Stop the other service or change the host port in `docker-compose.yml`.
- **The SQL Server container exits.** Not enough Docker memory; raise the limit (`.wslconfig` on Windows) and retry.
- **Scripts fail with odd characters.** A line-ending problem on a Windows clone; the repo ships `.gitattributes`, so re-clone.

## License

[MIT](LICENSE)
