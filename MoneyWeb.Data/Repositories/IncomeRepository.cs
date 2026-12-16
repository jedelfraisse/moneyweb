using Dapper;
using Microsoft.Data.SqlClient;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Repositories;

public class IncomeRepository(string connectionString) : IIncomeRepository
{
    private SqlConnection Connect() => new(connectionString);

    public async Task<IEnumerable<Income>> GetAllAsync(int userId, bool activeOnly = true)
    {
        using var conn = Connect();
        var where = activeOnly ? "AND i.IsActive = 1" : string.Empty;
        var sql = $"""
            SELECT i.*, b.Id, b.Name, b.AccountType, b.CurrentBalance, b.Notes
            FROM Income i
            LEFT JOIN BankAccounts b ON b.Id = i.BankAccountId AND b.UserId = i.UserId
            WHERE i.UserId = @UserId {where}
            ORDER BY i.Name
            """;
        var results = await conn.QueryAsync<Income, BankAccount, Income>(
            sql,
            (income, bank) => { income.BankAccount = bank; return income; },
            new { UserId = userId },
            splitOn: "Id");
        return results;
    }

    public async Task<Income?> GetByIdAsync(int id, int userId)
    {
        using var conn = Connect();
        return await conn.QuerySingleOrDefaultAsync<Income>(
            "SELECT * FROM Income WHERE Id = @Id AND UserId = @UserId",
            new { Id = id, UserId = userId });
    }

    public async Task<int> CreateAsync(Income income)
    {
        using var conn = Connect();
        var sql = """
            INSERT INTO Income (UserId, BankAccountId, Name, Description, IncomeType, IsVariable,
                                EstimatedAmount, Frequency, NextPaymentDate, IsActive, IncludeInPlan, ExtraChecksShareBills, ReceivedOn, ReceivedAmount, Notes, CreatedAt, UpdatedAt)
            OUTPUT INSERTED.Id
            VALUES (@UserId, @BankAccountId, @Name, @Description, @IncomeType, @IsVariable,
                    @EstimatedAmount, @Frequency, @NextPaymentDate, @IsActive, @IncludeInPlan, @ExtraChecksShareBills, @ReceivedOn, @ReceivedAmount, @Notes, GETUTCDATE(), GETUTCDATE())
            """;
        return await conn.ExecuteScalarAsync<int>(sql, income);
    }

    public async Task UpdateAsync(Income income)
    {
        using var conn = Connect();
        var sql = """
            UPDATE Income SET
                BankAccountId = @BankAccountId, Name = @Name, Description = @Description,
                IncomeType = @IncomeType, IsVariable = @IsVariable, EstimatedAmount = @EstimatedAmount,
                Frequency = @Frequency, NextPaymentDate = @NextPaymentDate,
                IsActive = @IsActive, IncludeInPlan = @IncludeInPlan, ExtraChecksShareBills = @ExtraChecksShareBills,
                ReceivedOn = @ReceivedOn, ReceivedAmount = @ReceivedAmount, Notes = @Notes, UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
            """;
        await conn.ExecuteAsync(sql, income);
    }

    public async Task DeleteAsync(int id, int userId)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("UPDATE Debts SET PerPaycheckAmount = NULL, PerPaycheckIncomeId = NULL WHERE PerPaycheckIncomeId = @Id AND UserId = @UserId; DELETE FROM PaidFromIncomes WHERE IncomeId = @Id AND UserId = @UserId; DELETE FROM Income WHERE Id = @Id AND UserId = @UserId",
            new { Id = id, UserId = userId });
    }

    public async Task AdvanceNextPaymentAsync(int id, int userId)
    {
        var income = await GetByIdAsync(id, userId);
        if (income is null) return;
        income.NextPaymentDate = income.AdvancePaymentDate();
        await UpdateAsync(income);
    }

    /// <summary>
    /// Advances NextPaymentDate to the period following <paramref name="occurrenceDate"/> — the date of the
    /// specific occurrence actually being confirmed/skipped, rather than whatever NextPaymentDate currently
    /// holds. Use this instead of <see cref="AdvanceNextPaymentAsync"/> when the caller is reacting to a
    /// specific projected transaction (which may not be the one NextPaymentDate currently points at, e.g. if
    /// occurrences were handled out of order), to avoid advancing from the wrong baseline.
    /// </summary>
    public async Task AdvanceNextPaymentFromAsync(int id, int userId, DateOnly occurrenceDate)
    {
        var income = await GetByIdAsync(id, userId);
        if (income is null) return;
        income.NextPaymentDate = occurrenceDate;
        income.NextPaymentDate = income.AdvancePaymentDate();
        await UpdateAsync(income);
    }

    public async Task<IEnumerable<Income>> GetSharedWithMeAsync(int userId)
    {
        using var conn = Connect();
        var sql = """
            SELECT DISTINCT i.*, u.DisplayName AS OwnerDisplayName
            FROM Income i
            INNER JOIN Users u ON u.Id = i.UserId
            WHERE i.UserId != @UserId
              AND i.IsActive = 1
              AND EXISTS (
                SELECT 1 FROM SharePermissions sp
                WHERE sp.EntityType = 1
                  AND sp.EntityId = i.Id
                  AND (
                    sp.SharedWithUserId = @UserId
                    OR (sp.SharedWithGroupId IS NOT NULL AND EXISTS (
                        SELECT 1 FROM UserGroupMembers m
                        WHERE m.GroupId = sp.SharedWithGroupId
                          AND m.UserId = @UserId AND m.Status = 1
                    ))
                  )
              )
            ORDER BY i.Name
            """;
        return await conn.QueryAsync<Income>(sql, new { UserId = userId });
    }

    public async Task RestoreNextPaymentAsync(int id, int userId, DateOnly expectedCurrent, DateOnly previous)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            """
            UPDATE Income SET NextPaymentDate = @Previous, UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId AND NextPaymentDate = @Expected
            """, new { Id = id, UserId = userId, Expected = expectedCurrent, Previous = previous });
    }

    public async Task<IEnumerable<PaidFromIncome>> GetPaidFromAsync(int userId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<PaidFromIncome>("SELECT * FROM PaidFromIncomes WHERE UserId = @UserId", new { UserId = userId });
    }

    public async Task<IReadOnlyList<int>> GetPaidFromAsync(int userId, PlanItemType itemType, int itemId)
    {
        using var conn = Connect();
        return (await conn.QueryAsync<int>(
            "SELECT IncomeId FROM PaidFromIncomes WHERE UserId = @UserId AND ItemType = @ItemType AND ItemId = @ItemId",
            new { UserId = userId, ItemType = (int)itemType, ItemId = itemId })).ToList();
    }

    public async Task SetPaidFromAsync(int userId, PlanItemType itemType, int itemId, IEnumerable<int> incomeIds)
    {
        var ids = incomeIds.Distinct().ToList();
        using var conn = Connect();
        await conn.OpenAsync();
        using var tx = conn.BeginTransaction();
        var item = new { UserId = userId, ItemType = (int)itemType, ItemId = itemId, Ids = ids };
        await conn.ExecuteAsync(ids.Count == 0
            ? "DELETE FROM PaidFromIncomes WHERE UserId = @UserId AND ItemType = @ItemType AND ItemId = @ItemId"
            : "DELETE FROM PaidFromIncomes WHERE UserId = @UserId AND ItemType = @ItemType AND ItemId = @ItemId AND IncomeId NOT IN @Ids",
            item, tx);
        if (ids.Count > 0)
            // Only the user's own incomes; ones already chosen keep their row (and percent).
            await conn.ExecuteAsync("""
                INSERT INTO PaidFromIncomes (UserId, ItemType, ItemId, IncomeId)
                SELECT @UserId, @ItemType, @ItemId, i.Id FROM Income i
                WHERE i.UserId = @UserId AND i.Id IN @Ids
                  AND NOT EXISTS (SELECT 1 FROM PaidFromIncomes p WHERE p.ItemType = @ItemType AND p.ItemId = @ItemId AND p.IncomeId = i.Id)
                """, item, tx);
        tx.Commit();
    }
}
