using System.ComponentModel.DataAnnotations;

namespace HelpdeskApi.Tickets;

public static class TicketStatus
{
    public const string Open = "open";
    public const string InProgress = "in_progress";
    public const string Resolved = "resolved";
    public const string Closed = "closed";

    public static readonly string[] All = [Open, InProgress, Resolved, Closed];
}

/// <summary>Body for POST /tickets and PUT /tickets/{id}.</summary>
public sealed record TicketRequest(
    [property: Required, StringLength(200, MinimumLength = 1)] string? Title,
    [property: StringLength(4000)] string? Description,
    [property: AllowedValues(null, "open", "in_progress", "resolved", "closed")] string? Status);

public sealed record TicketResponse(
    long Id,
    string Title,
    string? Description,
    string Status,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public sealed record TicketPage(IReadOnlyList<TicketResponse> Items, string? NextCursor);

/// <summary>Row shape read by Dapper; RowVersion feeds the ETag.</summary>
public sealed class TicketRow
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public string? Description { get; init; }
    public string Status { get; init; } = TicketStatus.Open;
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public byte[] RowVersion { get; init; } = [];

    public TicketResponse ToResponse() =>
        new(Id, Title, Description, Status,
            DateTime.SpecifyKind(CreatedAt, DateTimeKind.Utc),
            DateTime.SpecifyKind(UpdatedAt, DateTimeKind.Utc));
}
