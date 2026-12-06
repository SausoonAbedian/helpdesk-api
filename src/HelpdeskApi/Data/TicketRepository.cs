using System.Data;
using Dapper;
using HelpdeskApi.Paging;
using HelpdeskApi.Tickets;

namespace HelpdeskApi.Data;

public enum WriteOutcome { Ok, NotFound, PreconditionFailed }

/// <summary>Plain parameterised SQL through Dapper. No ORM, so every query is visible here.</summary>
public sealed class TicketRepository(SqlConnectionFactory factory)
{
    private const string Columns =
        "id AS Id, title AS Title, description AS Description, status AS Status, " +
        "created_at AS CreatedAt, updated_at AS UpdatedAt, row_version AS RowVersion";

    public async Task<TicketRow?> GetAsync(long id, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<TicketRow>(new CommandDefinition(
            $"SELECT {Columns} FROM dbo.tickets WHERE id = @id;", new { id }, cancellationToken: ct));
    }

    /// <summary>Inserts inside the caller's transaction, so the idempotency key can be written in the same one.</summary>
    public static Task<TicketRow> InsertAsync(IDbConnection connection, IDbTransaction tx, TicketRequest request, CancellationToken ct) =>
        connection.QuerySingleAsync<TicketRow>(new CommandDefinition(
            $"""
            INSERT INTO dbo.tickets (title, description, status)
            OUTPUT inserted.id AS Id, inserted.title AS Title, inserted.description AS Description,
                   inserted.status AS Status, inserted.created_at AS CreatedAt,
                   inserted.updated_at AS UpdatedAt, inserted.row_version AS RowVersion
            VALUES (@Title, @Description, @Status);
            """,
            new { request.Title, request.Description, Status = request.Status ?? TicketStatus.Open },
            tx, cancellationToken: ct));

    /// <summary>
    /// Optimistic concurrency: the WHERE clause includes the rowversion the client last saw.
    /// Zero rows affected means either the ticket is gone (404) or someone changed it first (412).
    /// </summary>
    public async Task<(WriteOutcome Outcome, TicketRow? Row)> UpdateAsync(long id, byte[] expectedVersion, TicketRequest request, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<TicketRow>(new CommandDefinition(
            """
            UPDATE dbo.tickets
               SET title = @Title, description = @Description, status = @Status, updated_at = SYSUTCDATETIME()
            OUTPUT inserted.id AS Id, inserted.title AS Title, inserted.description AS Description,
                   inserted.status AS Status, inserted.created_at AS CreatedAt,
                   inserted.updated_at AS UpdatedAt, inserted.row_version AS RowVersion
             WHERE id = @id AND row_version = @expectedVersion;
            """,
            new { id, expectedVersion, request.Title, request.Description, Status = request.Status ?? TicketStatus.Open },
            cancellationToken: ct));

        if (row is not null) return (WriteOutcome.Ok, row);
        return (await ExistsAsync(connection, id, ct) ? WriteOutcome.PreconditionFailed : WriteOutcome.NotFound, null);
    }

    public async Task<WriteOutcome> DeleteAsync(long id, byte[] expectedVersion, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.tickets WHERE id = @id AND row_version = @expectedVersion;",
            new { id, expectedVersion }, cancellationToken: ct));

        if (affected == 1) return WriteOutcome.Ok;
        return await ExistsAsync(connection, id, ct) ? WriteOutcome.PreconditionFailed : WriteOutcome.NotFound;
    }

    /// <summary>
    /// Keyset page: rows strictly after the cursor in (created_at, id) order.
    /// Reads limit + 1 rows to know whether a next page exists without a COUNT.
    /// </summary>
    public async Task<(IReadOnlyList<TicketRow> Rows, bool HasMore)> ListAsync(int limit, Cursor? after, string? status, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var rows = (await connection.QueryAsync<TicketRow>(new CommandDefinition(
            $"""
            SELECT TOP (@take) {Columns}
              FROM dbo.tickets
             WHERE (@status IS NULL OR status = @status)
               AND (@hasCursor = 0
                    OR created_at > @cursorCreatedAt
                    OR (created_at = @cursorCreatedAt AND id > @cursorId))
             ORDER BY created_at, id
            OPTION (RECOMPILE);
            """,
            ListParameters(limit, after, status),
            cancellationToken: ct))).ToList();

        var hasMore = rows.Count > limit;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        return (rows, hasMore);
    }

    private static DynamicParameters ListParameters(int limit, Cursor? after, string? status)
    {
        var parameters = new DynamicParameters();
        parameters.Add("take", limit + 1);
        parameters.Add("status", status, DbType.AnsiString, size: 20);
        parameters.Add("hasCursor", after.HasValue ? 1 : 0);
        // Dapper sends DateTime as SQL datetime by default, which rounds to ~3 ms and cannot hold
        // DateTime.MinValue. The column is datetime2(3), so the cursor must be sent as datetime2.
        parameters.Add("cursorCreatedAt", after?.CreatedAt ?? DateTime.MinValue, DbType.DateTime2);
        parameters.Add("cursorId", after?.Id ?? 0L);
        return parameters;
    }

    private static Task<bool> ExistsAsync(IDbConnection connection, long id, CancellationToken ct) =>
        connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tickets WHERE id = @id) THEN 1 ELSE 0 END AS BIT);",
            new { id }, cancellationToken: ct));
}
