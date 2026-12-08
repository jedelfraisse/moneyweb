using Dapper;
using Microsoft.Data.SqlClient;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Repositories;

public class CashFlowActionLogRepository(string connectionString) : ICashFlowActionLogRepository
{
    private const int KeepDays = 30;

    private SqlConnection Connect() => new(connectionString);

    public async Task<int> CreateAsync(CashFlowActionLog log)
    {
        using var conn = Connect();
        return await conn.ExecuteScalarAsync<int>(
            $"""
            DELETE FROM CashFlowActionLog WHERE UserId = @UserId AND CreatedAt < DATEADD(day, -{KeepDays}, GETUTCDATE());
            INSERT INTO CashFlowActionLog (UserId, BankAccountId, Action, TransactionDate, Description, Amount, Snapshot, CreatedAt)
            OUTPUT INSERTED.Id
            VALUES (@UserId, @BankAccountId, @Action, @TransactionDate, @Description, @Amount, @Snapshot, GETUTCDATE());
            """, log);
    }

    public async Task<CashFlowActionLog?> GetByIdAsync(int id, int userId)
    {
        using var conn = Connect();
        return await conn.QuerySingleOrDefaultAsync<CashFlowActionLog>(
            "SELECT * FROM CashFlowActionLog WHERE Id = @Id AND UserId = @UserId", new { Id = id, UserId = userId });
    }

    public async Task<IEnumerable<CashFlowActionLog>> GetRecentAsync(int userId, int? bankAccountId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<CashFlowActionLog>(
            $"""
            SELECT * FROM CashFlowActionLog
            WHERE UserId = @UserId AND UndoneAt IS NULL AND CreatedAt >= DATEADD(day, -{KeepDays}, GETUTCDATE())
              AND (@BankAccountId IS NULL OR BankAccountId = @BankAccountId)
            ORDER BY CreatedAt DESC, Id DESC
            """, new { UserId = userId, BankAccountId = bankAccountId });
    }

    public async Task<bool> MarkUndoneAsync(int id, int userId)
    {
        using var conn = Connect();
        return await conn.ExecuteAsync(
            "UPDATE CashFlowActionLog SET UndoneAt = GETUTCDATE() WHERE Id = @Id AND UserId = @UserId AND UndoneAt IS NULL",
            new { Id = id, UserId = userId }) == 1;
    }
}
