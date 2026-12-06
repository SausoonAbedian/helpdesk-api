# Status codes

Every status code the API returns, and why. All error responses are RFC 9457 ProblemDetails
(`application/problem+json`) with a `traceId` extension, so a log line can be matched to a response.
`evidence/bad-requests.txt` shows eight of these from a real run.

| Endpoint | Outcome | Status | Why |
|---|---|---|---|
| `POST /tickets` | Created | 201 | `Location` and `ETag` headers are set. |
| `POST /tickets` with `Idempotency-Key` | Key seen before, same body | 201 (replayed) | The stored response is returned byte for byte, with `Idempotent-Replayed: true`. The client asked for the same thing twice, so it gets the same answer twice. |
| `POST /tickets` with `Idempotency-Key` | Key seen before, different body | 422 | The request is well formed, but it cannot be processed with that key. See "400 versus 422" below. |
| `POST /tickets` with `Idempotency-Key` | Two identical requests in flight at once | 201 for both | No 409. The second insert of the key blocks on the primary key until the first commits, gets a duplicate-key error, rolls back its ticket and replays the stored response. `evidence/idempotency-race.txt`. |
| `POST`, `PUT` | Validation failed (missing or too long title, unknown status, wrong JSON type, empty or malformed body) | 400 | `ValidationProblem` with an `errors` object per field. |
| `POST` | `Idempotency-Key` longer than 100 characters | 400 | Same shape as validation errors. |
| `GET /tickets` | Bad `limit`, `cursor` or `status` query value | 400 | A cursor not produced by this API is a client error, not a 500. |
| `GET /tickets/{id}` | Found | 200 | `ETag` header set from the row's `rowversion`. |
| `GET /tickets` | Page returned | 200 | Body is `{ items, nextCursor }`; `nextCursor` is `null` on the last page. |
| `PUT /tickets/{id}` | Updated | 200 | New `ETag` returned. |
| `DELETE /tickets/{id}` | Deleted | 204 | |
| `GET`, `PUT`, `DELETE /tickets/{id}` | No such ticket | 404 | |
| `PUT`, `DELETE` | No `If-Match` header | 428 | RFC 6585. The server refuses a blind overwrite rather than allowing a lost update. |
| `PUT`, `DELETE` | `If-Match` does not match the current `ETag`, or is not a strong ETag from this API | 412 | Someone changed the ticket after you read it. GET it again and retry. `evidence/concurrent-update.txt`. |
| any `/tickets` route | Method not allowed (for example `PATCH`) | 405 | Produced by routing; turned into ProblemDetails by `UseStatusCodePages`. |
| `POST`, `PUT` | `Content-Type` is not JSON | 415 | Produced by the minimal API body binder. |
| any | Unhandled exception | 500 | `UseExceptionHandler` returns ProblemDetails with a `traceId` and no stack trace. The `/fault` route that forces this exists only when `ENABLE_FAULT_ROUTE=1` (`docker-compose.fault.yml`). |
| `GET /health` | Running | 200 | |

## 400 versus 422

- **400** when the request itself is wrong: it does not parse, a field is missing or invalid, or a
  query value is malformed. The client can fix it by changing the request.
- **422** for one case only: the request is valid on its own, but its `Idempotency-Key` was already
  used for a *different* body. Nothing is wrong with the JSON. The conflict is between this request
  and an earlier one, so a plain 400 would mislead.

## Codes deliberately not used

- **409 Conflict** for in-flight duplicates. The race is resolved by the database (the key's primary
  key) and the loser replays the winner's response, so the client never needs to retry.
- **422 for validation errors.** Some APIs use 422 there. This one keeps 400, which is the ASP.NET
  Core default for `ValidationProblem`, and saves 422 for the key-reuse case so it carries meaning.
