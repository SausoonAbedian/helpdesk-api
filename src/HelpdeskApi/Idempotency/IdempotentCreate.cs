using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using HelpdeskApi.Data;
using HelpdeskApi.Tickets;
using Microsoft.Data.SqlClient;

namespace HelpdeskApi.Idempotency;

public sealed record StoredResponse(int StatusCode, string Body, string? ETag, string? Location);

public abstract record CreateResult
{
    public sealed record Created(StoredResponse Response) : CreateResult;
    public sealed record Replayed(StoredResponse Response) : CreateResult;
    public sealed record KeyReusedWithDifferentBody : CreateResult;
}

/// <summary>
/// POST /tickets with an Idempotency-Key.
/// The ticket and the key row are written in one transaction, so they always exist together.
/// If two requests with the same key race, the second key insert waits on the first one's lock,
/// then fails with a primary key violation once the first commits. Its own ticket insert is rolled back,
/// and it answers with the stored response, so the client sees one ticket and two identical responses.
/// </summary>
public sealed class IdempotentCreate(SqlConnectionFactory factory, JsonSerializerOptions json)
{
    private const int PrimaryKeyViolation = 2627;
    private const int UniqueIndexViolation = 2601;

    public static string Hash(TicketRequest request, JsonSerializerOptions json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, json))));

    public async Task<CreateResult> CreateAsync(string key, TicketRequest request, CancellationToken ct)
    {
        var hash = Hash(request, json);

        // Fast path: a key we have already answered.
        var existing = await FindAsync(key, ct);
        if (existing is not null) return Compare(existing.Value, hash);

        await using var connection = await factory.OpenAsync(ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        try
        {
            var row = await TicketRepository.InsertAsync(connection, tx, request, ct);
            var response = new StoredResponse(
                StatusCodes.Status201Created,
                JsonSerializer.Serialize(row.ToResponse(), json),
                ETag.From(row.RowVersion),
                $"/tickets/{row.Id}");

            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO dbo.idempotency_keys (idempotency_key, request_hash, status_code, response_body, response_etag, location)
                VALUES (@key, @hash, @StatusCode, @Body, @ETag, @Location);
                """,
                new { key, hash, response.StatusCode, response.Body, response.ETag, response.Location },
                tx, cancellationToken: ct));

            await tx.CommitAsync(ct);
            return new CreateResult.Created(response);
        }
        catch (SqlException ex) when (ex.Number is PrimaryKeyViolation or UniqueIndexViolation)
        {
            // Another request with the same key committed first. Undo our ticket and answer with theirs.
            await tx.RollbackAsync(ct);
            var winner = await FindAsync(key, ct)
                ?? throw new InvalidOperationException("Idempotency key violated but no stored row was found.");
            return Compare(winner, hash);
        }
    }

    private static CreateResult Compare((string Hash, StoredResponse Response) stored, string hash) =>
        stored.Hash == hash
            ? new CreateResult.Replayed(stored.Response)
            : new CreateResult.KeyReusedWithDifferentBody();

    private async Task<(string Hash, StoredResponse Response)?> FindAsync(string key, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<KeyRow>(new CommandDefinition(
            """
            SELECT request_hash AS RequestHash, status_code AS StatusCode, response_body AS ResponseBody,
                   response_etag AS ResponseEtag, location AS Location
              FROM dbo.idempotency_keys WHERE idempotency_key = @key;
            """,
            new { key }, cancellationToken: ct));

        return row is null
            ? null
            : (row.RequestHash, new StoredResponse(row.StatusCode, row.ResponseBody, row.ResponseEtag, row.Location));
    }

    private sealed class KeyRow
    {
        public string RequestHash { get; init; } = "";
        public int StatusCode { get; init; }
        public string ResponseBody { get; init; } = "";
        public string? ResponseEtag { get; init; }
        public string? Location { get; init; }
    }
}
