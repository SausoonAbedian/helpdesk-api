using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using HelpdeskApi.Data;
using HelpdeskApi.Idempotency;
using HelpdeskApi.Paging;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace HelpdeskApi.Tickets;

public static class TicketEndpoints
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 100;
    private const int MaxIdempotencyKeyLength = 100;

    public static RouteGroupBuilder MapTickets(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/tickets").WithTags("Tickets");

        group.MapGet("/", List).WithName("ListTickets")
            .WithSummary("Keyset-paginated list, ordered by created_at then id.");
        group.MapGet("/{id:long}", Get).WithName("GetTicket");
        group.MapPost("/", Create).WithName("CreateTicket")
            .WithSummary("Create a ticket. Send an Idempotency-Key header to make retries safe.");
        group.MapPut("/{id:long}", Update).WithName("UpdateTicket")
            .WithSummary("Replace a ticket. Requires If-Match with the ETag from the last GET.");
        group.MapDelete("/{id:long}", Delete).WithName("DeleteTicket")
            .WithSummary("Delete a ticket. Requires If-Match with the ETag from the last GET.");

        return group;
    }

    private static async Task<IResult> List(
        TicketRepository repository, HttpContext http, CancellationToken ct,
        int? limit = null, string? cursor = null, string? status = null)
    {
        var errors = new Dictionary<string, string[]>();
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit) errors["limit"] = [$"limit must be between 1 and {MaxLimit}."];

        Cursor? after = null;
        if (cursor is not null)
        {
            if (Cursor.TryDecode(cursor, out var decoded)) after = decoded;
            else errors["cursor"] = ["cursor is not a value returned by this API."];
        }

        if (status is not null && !TicketStatus.All.Contains(status))
            errors["status"] = [$"status must be one of: {string.Join(", ", TicketStatus.All)}."];

        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var (rows, hasMore) = await repository.ListAsync(take, after, status, ct);
        var next = hasMore ? new Cursor(rows[^1].CreatedAt, rows[^1].Id).Encode() : null;
        return TypedResults.Ok(new TicketPage(rows.Select(r => r.ToResponse()).ToList(), next));
    }

    private static async Task<IResult> Get(long id, TicketRepository repository, HttpContext http, CancellationToken ct)
    {
        var row = await repository.GetAsync(id, ct);
        if (row is null) return NotFound(id);

        http.Response.Headers.ETag = ETag.From(row.RowVersion);
        return TypedResults.Ok(row.ToResponse());
    }

    private static async Task<IResult> Create(
        TicketRequest request, HttpContext http, SqlConnectionFactory factory,
        IdempotentCreate idempotent, IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> jsonOptions, CancellationToken ct)
    {
        if (Validate(request) is { } invalid) return invalid;

        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrEmpty(key))
        {
            // No key: a plain create. Retrying this request may create a duplicate, which is the client's choice.
            await using var connection = await factory.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            var row = await TicketRepository.InsertAsync(connection, tx, request, ct);
            await tx.CommitAsync(ct);

            http.Response.Headers.ETag = ETag.From(row.RowVersion);
            return TypedResults.Created($"/tickets/{row.Id}", row.ToResponse());
        }

        if (key.Length > MaxIdempotencyKeyLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["Idempotency-Key"] = [$"Idempotency-Key must be at most {MaxIdempotencyKeyLength} characters."],
            });
        }

        var result = await idempotent.CreateAsync(key, request, ct);
        switch (result)
        {
            case CreateResult.Created(var stored):
                return Stored(http, stored, replayed: false);
            case CreateResult.Replayed(var stored):
                return Stored(http, stored, replayed: true);
            default:
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    title: "Idempotency-Key reused with a different request body",
                    detail: "This key was already used for a different request. Use a new key for a new ticket.");
        }
    }

    private static async Task<IResult> Update(long id, TicketRequest request, HttpContext http, TicketRepository repository, CancellationToken ct)
    {
        if (Validate(request) is { } invalid) return invalid;
        if (RequireIfMatch(http, out var version) is { } precondition) return precondition;

        var (outcome, row) = await repository.UpdateAsync(id, version, request, ct);
        switch (outcome)
        {
            case WriteOutcome.Ok:
                http.Response.Headers.ETag = ETag.From(row!.RowVersion);
                return TypedResults.Ok(row.ToResponse());
            case WriteOutcome.NotFound:
                return NotFound(id);
            default:
                return Stale(id);
        }
    }

    private static async Task<IResult> Delete(long id, HttpContext http, TicketRepository repository, CancellationToken ct)
    {
        if (RequireIfMatch(http, out var version) is { } precondition) return precondition;

        return await repository.DeleteAsync(id, version, ct) switch
        {
            WriteOutcome.Ok => TypedResults.NoContent(),
            WriteOutcome.NotFound => NotFound(id),
            _ => Stale(id),
        };
    }

    private static IResult Stored(HttpContext http, StoredResponse stored, bool replayed)
    {
        if (stored.ETag is not null) http.Response.Headers.ETag = stored.ETag;
        if (stored.Location is not null) http.Response.Headers.Location = stored.Location;
        if (replayed) http.Response.Headers["Idempotent-Replayed"] = "true";
        return Results.Content(stored.Body, "application/json", statusCode: stored.StatusCode);
    }

    /// <summary>400 with field errors. Malformed input is a client error the client can fix; see docs/status-codes.md.</summary>
    private static IResult? Validate(TicketRequest request)
    {
        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true))
            return null;

        var errors = results
            .SelectMany(r => r.MemberNames.DefaultIfEmpty("").Select(m => (Member: ToCamel(m), r.ErrorMessage)))
            .GroupBy(e => e.Member)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage ?? "Invalid value.").ToArray());
        return TypedResults.ValidationProblem(errors);
    }

    private static IResult? RequireIfMatch(HttpContext http, out byte[] version)
    {
        version = [];
        var header = http.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrEmpty(header))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status428PreconditionRequired,
                title: "If-Match header required",
                detail: "Send the ETag from your last GET in If-Match, so a concurrent change is not overwritten.");
        }

        if (!ETag.TryParse(header, out version))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status412PreconditionFailed,
                title: "If-Match does not match",
                detail: "If-Match must be a single strong ETag returned by this API.");
        }

        return null;
    }

    private static IResult NotFound(long id) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Ticket not found", detail: $"No ticket with id {id}.");

    private static IResult Stale(long id) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status412PreconditionFailed,
            title: "Ticket was changed by someone else",
            detail: $"Ticket {id} changed after you read it. GET it again, reapply your change, and retry with the new ETag.");

    private static string ToCamel(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
