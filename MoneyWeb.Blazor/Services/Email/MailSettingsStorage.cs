using Dapper;
using Delfraisse.Mail;
using Microsoft.Data.SqlClient;

namespace MoneyWeb.Blazor.Services.Email;

/// <summary>
/// Where the shared mail package (SharedCode's Delfraisse.Mail) keeps this site's mail setup: rows in the MailSettings
/// table (the account, the encrypted password, limits, a pause, the bounce check's place). The package decides what's
/// stored; this only saves it.
/// </summary>
public sealed class MailSettingsStorage(IConfiguration config) : IMailSettingsStorage
{
    private readonly string _connectionString = config.GetConnectionString("moneyweb")
        ?? throw new InvalidOperationException("Connection string 'moneyweb' not found.");

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var conn = new SqlConnection(_connectionString);
        return await conn.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
            "SELECT [Value] FROM MailSettings WHERE [Key] = @Key", new { Key = key }, cancellationToken: cancellationToken));
    }

    public async Task SetAsync(string key, string? value, CancellationToken cancellationToken = default)
    {
        await using var conn = new SqlConnection(_connectionString);
        var sql = value is null
            ? "DELETE FROM MailSettings WHERE [Key] = @Key"
            : """
              MERGE MailSettings WITH (HOLDLOCK) AS t
              USING (SELECT @Key AS [Key]) AS s ON t.[Key] = s.[Key]
              WHEN MATCHED THEN UPDATE SET [Value] = @Value, UpdatedAtUtc = SYSUTCDATETIME()
              WHEN NOT MATCHED THEN INSERT ([Key], [Value]) VALUES (@Key, @Value);
              """;
        await conn.ExecuteAsync(new CommandDefinition(sql, new { Key = key, Value = value }, cancellationToken: cancellationToken));
    }
}
