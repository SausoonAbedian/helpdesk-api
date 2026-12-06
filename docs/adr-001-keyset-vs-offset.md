# ADR 001: Keyset pagination instead of OFFSET

**Status:** accepted

## Context

`GET /tickets` returns tickets in the order they were created. Two common ways to page:

- **OFFSET/FETCH**: `ORDER BY created_at, id OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY`.
  The client sends a page number.
- **Keyset (cursor)**: `WHERE (created_at, id) > (@lastCreatedAt, @lastId) ORDER BY created_at, id`.
  The client sends an opaque cursor taken from the previous page.

Tickets are inserted all the time, and a client walking the list (an export job, a sync) must not
see a ticket twice or skip one.

## Decision

Keyset pagination on `(created_at, id)`, with a base64url cursor that encodes both values.
`id` is the tie-break, because many tickets can share a `created_at` value. The index
`ix_tickets_created_at_id (created_at, id)` supports the seek. The API reads `limit + 1` rows to know
whether there is a next page, so it never runs a `COUNT`.

## Consequences

Good:

- **Stable under inserts.** A row inserted while a client is paging never shifts the pages, so there
  are no duplicates and no skipped rows. `evidence/walk.txt`: 101 pages walked while 10 tickets were
  inserted, 0 duplicates, 0 pre-existing tickets missed.
- **Cost does not grow with depth.** A page is an index seek plus 100 rows. In `evidence/walk.txt`, the
  page after row 9,000 cost 7 logical reads with keyset and 99 with `OFFSET 9000`. OFFSET has to read
  and throw away every skipped row, so its cost grows linearly with the page number.

Bad:

- **No jumping to page 50.** You can only go forward from a cursor. A UI with numbered pages cannot be
  built on this alone.
- **The sort key must be unique.** `created_at` alone is not, so `id` is added. Every new sort order
  needs its own index and its own cursor shape.
- **No total count** in the response. A client that needs one must ask for it separately.

## Who would need OFFSET instead

An admin screen with numbered pages over a small table, where "page 3 of 12" matters more than
stability under writes. For a table of a few thousand rows the cost difference does not matter.

## How the seed makes this a real test

`scripts/seed-10k.ps1` inserts 10,000 tickets with only 100 distinct `created_at` values, so about 100
rows share each timestamp. A cursor that used `created_at` alone would lose rows at every page
boundary. The `id` tie-break is what makes the walk come out with 0 missing.

---

## Second decision: minimal APIs instead of controllers

**Decision:** endpoints are minimal APIs in one endpoint group file (`Tickets/TicketEndpoints.cs`),
not MVC controllers.

**Why:** five endpoints on one resource. Minimal APIs keep the route, the binding and the result in
one place, return typed results (`TypedResults.ValidationProblem`, `TypedResults.Problem`) and feed
the built-in OpenAPI document with no extra attributes. Controllers would add a base class, filters
and model-binding conventions that this API does not need.

**When controllers would win:** many resources with shared filters, conventions and model binding
customisation, or a team that already has controller-based standards.
