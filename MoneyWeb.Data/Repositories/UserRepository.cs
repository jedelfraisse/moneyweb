using Dapper;
using Microsoft.Data.SqlClient;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Repositories;

public class UserRepository(string connectionString) : IUserRepository
{
    private SqlConnection Connect() => new(connectionString);

    public async Task<User?> GetByEntraObjectIdAsync(string entraObjectId)
    {
        using var conn = Connect();
        return await conn.QuerySingleOrDefaultAsync<User>(
            "SELECT * FROM Users WHERE EntraObjectId = @EntraObjectId",
            new { EntraObjectId = entraObjectId });
    }

    public async Task<User?> GetByEmailAsync(string email)
    {
        using var conn = Connect();
        return await conn.QuerySingleOrDefaultAsync<User>(
            "SELECT * FROM Users WHERE Email = @Email",
            new { Email = email });
    }

    public async Task<User?> GetByIdAsync(int id)
    {
        using var conn = Connect();
        return await conn.QuerySingleOrDefaultAsync<User>(
            "SELECT * FROM Users WHERE Id = @Id", new { Id = id });
    }

    public async Task<IEnumerable<User>> GetAllAsync()
    {
        using var conn = Connect();
        return await conn.QueryAsync<User>("SELECT * FROM Users WHERE IsDemo = 0 ORDER BY DisplayName");
    }

    public async Task<int> CreateDemoAsync(int ownerUserId, string name)
    {
        using var conn = Connect();
        return await conn.ExecuteScalarAsync<int>($"""
            INSERT INTO Users (EntraObjectId, Email, DisplayName, PostalCode, IsApproved, IsDeclined, DeclineReason, RequestReason,
                               IsAdmin, NewsletterOptIn, LastLoginClaimsJson, CreatedAt, IsDemo, DemoOwnerUserId, ShowFamily)
            OUTPUT INSERTED.Id
            VALUES (NULL, @Email, @Name, '', 1, 0, '', '', 0, 0, '', GETUTCDATE(), 1, @Owner, 1)
            """, new { Email = $"demo-{Guid.NewGuid():N}@{User.DemoEmailDomain}", Name = name, Owner = ownerUserId });
    }

    public async Task<IEnumerable<User>> GetDemosAsync(int ownerUserId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<User>(
            "SELECT * FROM Users WHERE IsDemo = 1 AND DemoOwnerUserId = @Owner ORDER BY CreatedAt", new { Owner = ownerUserId });
    }

    public async Task<int> CreateAsync(User user)
    {
        using var conn = Connect();
        // MERGE guards against the race condition where multiple concurrent requests
        // (HTTP pipeline + Blazor circuit) both attempt to provision the same user.
        // Keyed on Email — the identity anchor since login moved to passwordless (magic link/code).
        var sql = """
            MERGE Users WITH (HOLDLOCK) AS target
            USING (SELECT @Email AS Email) AS source
                ON target.Email = source.Email
            WHEN NOT MATCHED THEN
                INSERT (EntraObjectId, Email, DisplayName, PostalCode, IsApproved, IsDeclined, DeclineReason, RequestReason, IsAdmin, NewsletterOptIn, LastLoginClaimsJson, LastLoginAtUtc, CreatedAt)
                VALUES (@EntraObjectId, @Email, @DisplayName, @PostalCode, @IsApproved, @IsDeclined, @DeclineReason, @RequestReason, @IsAdmin, @NewsletterOptIn, @LastLoginClaimsJson, @LastLoginAtUtc, GETUTCDATE());

            SELECT Id FROM Users WHERE Email = @Email;
            """;
        return await conn.ExecuteScalarAsync<int>(sql, user);
    }

    public async Task UpdateAsync(User user)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE Users SET
                Email = @Email, DisplayName = @DisplayName, PostalCode = @PostalCode,
                IsApproved = @IsApproved, IsDeclined = @IsDeclined,
                DeclineReason = @DeclineReason, RequestReason = @RequestReason,
                IsAdmin = @IsAdmin,
                CashFlowHorizonMonths = @CashFlowHorizonMonths,
                ShowSinkingFunds = @ShowSinkingFunds,
                ShowLoans = @ShowLoans,
                ShowFamily = @ShowFamily,
                NewsletterOptIn = @NewsletterOptIn,
                LastLoginClaimsJson = @LastLoginClaimsJson,
                LastLoginAtUtc = @LastLoginAtUtc
            WHERE Id = @Id
            """, user);
    }

    public async Task SetDashboardAccountAsync(int userId, int? bankAccountId)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            "UPDATE Users SET DashboardAccountId = @AccountId WHERE Id = @Id",
            new { Id = userId, AccountId = bankAccountId });
    }

    public Task DeleteUserDataAsync(int userId) => DeleteOwnedRowsAsync(userId, deleteUser: true);

    public Task ClearUserDataAsync(int userId) => DeleteOwnedRowsAsync(userId, deleteUser: false);

    /// <summary>
    /// Every table with the user's rows, children before parents so the foreign keys (all NO ACTION) never block it:
    /// cash flow and logs, then items hanging off debts/bills/loans/kids, then those, then groups and accounts.
    /// Sharing rows go both ways (shared by them and shared with them). One transaction: all or nothing.
    /// </summary>
    private async Task DeleteOwnedRowsAsync(int userId, bool deleteUser)
    {
        using var conn = Connect();
        await conn.OpenAsync();
        using var tx = await conn.BeginTransactionAsync();
        try
        {
            await conn.ExecuteAsync($"""
                DELETE FROM CashFlowActionLog WHERE UserId = @U;
                DELETE FROM CashFlowTransactions WHERE UserId = @U;
                DELETE FROM PaidFromIncomes WHERE UserId = @U;
                DELETE FROM BillOccurrences WHERE UserId = @U;
                DELETE FROM Bills WHERE UserId = @U;
                DELETE FROM DebtFees WHERE UserId = @U;
                DELETE FROM Debts WHERE UserId = @U;
                DELETE FROM DebtGroups WHERE UserId = @U;
                DELETE FROM Income WHERE UserId = @U;
                DELETE FROM SinkingFunds WHERE UserId = @U;
                DELETE FROM LoanTransactions WHERE UserId = @U;
                DELETE FROM Loans WHERE UserId = @U;
                DELETE FROM KidTransactions WHERE UserId = @U;
                DELETE FROM ChoreCompletions WHERE UserId = @U;
                DELETE FROM Chores WHERE UserId = @U;
                DELETE FROM Kids WHERE UserId = @U;
                DELETE FROM SharePermissions WHERE GrantedByUserId = @U OR SharedWithUserId = @U
                    OR SharedWithGroupId IN (SELECT Id FROM UserGroups WHERE OwnerId = @U);
                DELETE FROM SharingContacts WHERE OwnerUserId = @U OR LinkedUserId = @U;
                DELETE FROM UserGroupMembers WHERE UserId = @U OR GroupId IN (SELECT Id FROM UserGroups WHERE OwnerId = @U);
                DELETE FROM UserGroups WHERE OwnerId = @U;
                UPDATE Users SET DashboardAccountId = NULL WHERE Id = @U;
                DELETE FROM BankAccounts WHERE UserId = @U;
                {(deleteUser ? "DELETE FROM Users WHERE Id = @U;" : "")}
                """, new { U = userId }, tx);
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }
}
