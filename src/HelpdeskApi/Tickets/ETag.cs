namespace HelpdeskApi.Tickets;

/// <summary>
/// Strong ETag built from the SQL Server rowversion, as a quoted hex string.
/// rowversion changes on every update, so a stale If-Match never matches.
/// </summary>
public static class ETag
{
    public static string From(byte[] rowVersion) => $"\"{Convert.ToHexString(rowVersion)}\"";

    /// <summary>Parses a single strong If-Match value back to rowversion bytes. "*" and weak tags are not accepted.</summary>
    public static bool TryParse(string? header, out byte[] rowVersion)
    {
        rowVersion = [];
        if (string.IsNullOrWhiteSpace(header)) return false;

        var value = header.Trim();
        if (value.Length < 3 || value[0] != '"' || value[^1] != '"') return false;

        try
        {
            rowVersion = Convert.FromHexString(value[1..^1]);
            return rowVersion.Length == 8;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
