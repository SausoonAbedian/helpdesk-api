using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;

namespace HelpdeskApi.Data;

/// <summary>
/// Creates the database if needed and applies sql/*.sql at start-up.
/// The SQL Server image has no init hook, so the API does it, retrying until
/// SQL Server accepts connections. Every script is written to be re-runnable.
/// </summary>
public static partial class SchemaRunner
{
    public static async Task ApplyAsync(string connectionString, string sqlDirectory, ILogger logger, CancellationToken ct)
    {
        var target = new SqlConnectionStringBuilder(connectionString);
        var database = target.InitialCatalog;
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString;

        await WaitForServerAsync(master, logger, ct);

        await using (var connection = new SqlConnection(master))
        {
            await connection.OpenAsync(ct);
            await connection.ExecuteAsync($"IF DB_ID(N'{database}') IS NULL CREATE DATABASE [{database}];");
        }

        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(ct);
            foreach (var file in Directory.GetFiles(sqlDirectory, "*.sql").Order())
            {
                var script = await File.ReadAllTextAsync(file, ct);
                foreach (var batch in BatchSeparator().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)))
                {
                    await connection.ExecuteAsync(batch);
                }
                logger.LogInformation("Applied schema script {File}", Path.GetFileName(file));
            }
        }
    }

    private static async Task WaitForServerAsync(string masterConnectionString, ILogger logger, CancellationToken ct)
    {
        const int maxAttempts = 30;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new SqlConnection(masterConnectionString);
                await connection.OpenAsync(ct);
                return;
            }
            catch (SqlException ex) when (attempt < maxAttempts)
            {
                logger.LogWarning("SQL Server not ready (attempt {Attempt}/{Max}): {Message}", attempt, maxAttempts, ex.Message);
                // After a failed open, the pool replays the same error for a while ("blocking period").
                // Clear it so the next attempt really tries the server again.
                SqlConnection.ClearAllPools();
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex BatchSeparator();
}
