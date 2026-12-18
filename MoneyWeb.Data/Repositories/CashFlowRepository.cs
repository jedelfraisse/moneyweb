using Dapper;
using Microsoft.Data.SqlClient;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Repositories;

public class CashFlowRepository(string connectionString) : ICashFlowRepository
{
    private SqlConnection Connect() => new(connectionString);

    public async Task<IEnumerable<CashFlowTransaction>> GetForAccountAsync(
        int bankAccountId, int userId, DateOnly from, DateOnly to)
    {
        using var conn = Connect();
        return await conn.QueryAsync<CashFlowTransaction>("""
            SELECT * FROM CashFlowTransactions
            WHERE BankAccountId = @BankAccountId
              AND UserId = @UserId
              AND TransactionDate >= @From
              AND TransactionDate <= @To
            ORDER BY TransactionDate, Id
            """, new { BankAccountId = bankAccountId, UserId = userId, From = from, To = to });
    }

    public async Task<IEnumerable<CashFlowTransaction>> GetForSourceAsync(int referenceId, int userId, TransactionCategory category)
    {
        using var conn = Connect();
        return await conn.QueryAsync<CashFlowTransaction>("""
            SELECT * FROM CashFlowTransactions
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId AND Category = @Category
            ORDER BY TransactionDate, Id
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category });
    }

    public async Task<IEnumerable<CashFlowTransaction>> GetForAccountBeforeAsync(
        int bankAccountId, int userId, DateOnly before)
    {
        using var conn = Connect();
        return await conn.QueryAsync<CashFlowTransaction>("""
            SELECT * FROM CashFlowTransactions
            WHERE BankAccountId = @BankAccountId
              AND UserId = @UserId
              AND TransactionDate < @Before
            ORDER BY TransactionDate, Id
            """, new { BankAccountId = bankAccountId, UserId = userId, Before = before });
    }

    public async Task DeleteProjectedForSourceAsync(int referenceId, int userId, TransactionCategory category)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            DELETE FROM CashFlowTransactions
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId
              AND Category = @Category AND IsProjected = 1 AND IsManualOverride = 0
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category });
    }

    public async Task DeleteProjectedForCategoryAsync(int userId, TransactionCategory category)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            DELETE FROM CashFlowTransactions
            WHERE UserId = @UserId AND Category = @Category AND IsProjected = 1 AND IsManualOverride = 0 AND IsSubmitted = 0
            """, new { UserId = userId, Category = (int)category });
    }

    public async Task DeleteProjectedForSourceUpToDateAsync(int referenceId, int userId, TransactionCategory category, DateOnly upToDate)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            DELETE FROM CashFlowTransactions
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId
              AND Category = @Category AND IsProjected = 1 AND IsManualOverride = 0
              AND TransactionDate <= @UpToDate
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category, UpToDate = upToDate });
    }

    public async Task<int> CountManualOverridesAsync(int debtGroupId, int userId)
    {
        using var conn = Connect();
        return await conn.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM CashFlowTransactions
            WHERE DebtGroupId = @GroupId AND UserId = @UserId
              AND IsProjected = 1 AND IsManualOverride = 1
            """, new { GroupId = debtGroupId, UserId = userId });
    }

    public async Task DeleteProjectedForGroupAsync(int debtGroupId, int userId, bool includeManualOverrides)
    {
        using var conn = Connect();
        var overrideFilter = includeManualOverrides ? "" : "AND IsManualOverride = 0";
        await conn.ExecuteAsync($"""
            DELETE FROM CashFlowTransactions
            WHERE DebtGroupId = @GroupId AND UserId = @UserId
              AND IsProjected = 1 {overrideFilter}
            """, new { GroupId = debtGroupId, UserId = userId });
    }

    public async Task BulkInsertProjectedAsync(IEnumerable<CashFlowTransaction> transactions)
    {
        using var conn = Connect();
        await conn.OpenAsync();
        using var tx = conn.BeginTransaction();
        const string sql = """
            INSERT INTO CashFlowTransactions
                (UserId, BankAccountId, TransactionDate, Description, Amount, Category,
                 ReferenceId, DebtGroupId, IsProjected, IsManualOverride, IsAutoDraft, GeneratedByStrategy, TransferId, CreatedAt, UpdatedAt)
            VALUES
                (@UserId, @BankAccountId, @TransactionDate, @Description, @Amount, @Category,
                 @ReferenceId, @DebtGroupId, 1, 0, @IsAutoDraft, @GeneratedByStrategy, @TransferId, GETUTCDATE(), GETUTCDATE())
            """;
        foreach (var t in transactions)
            await conn.ExecuteAsync(sql, new
            {
                t.UserId, t.BankAccountId, t.TransactionDate, t.Description,
                t.Amount, Category = (int)t.Category, t.ReferenceId, t.DebtGroupId,
                t.IsAutoDraft, t.TransferId,
                GeneratedByStrategy = t.GeneratedByStrategy.HasValue ? (int?)t.GeneratedByStrategy.Value : null
            }, tx);
        tx.Commit();
    }

    public async Task UpdateManualOverrideDateAsync(int id, int userId, DateOnly newDate, decimal? newAmount = null)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET TransactionDate = @Date, Amount = COALESCE(@Amount, Amount), IsManualOverride = 1,
                WasManualBeforeMove = CASE WHEN MovedFromAccountId IS NOT NULL THEN 1 ELSE WasManualBeforeMove END,
                UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
            """, new { Id = id, UserId = userId, Date = newDate, Amount = newAmount });
    }

    public async Task SetPaymentAccountAsync(int id, int userId, int bankAccountId, int? movedFromAccountId, bool wasManualBeforeMove,
        bool isManualOverride)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET BankAccountId = @BankAccountId, MovedFromAccountId = @MovedFrom, WasManualBeforeMove = @WasManual,
                IsManualOverride = @IsManual, UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId AND IsProjected = 1
            """, new { Id = id, UserId = userId, BankAccountId = bankAccountId, MovedFrom = movedFromAccountId,
                       WasManual = wasManualBeforeMove, IsManual = isManualOverride });
    }

    public async Task MarkAsSubmittedAsync(int id, int userId, DateOnly expectedPayDate, decimal? newAmount = null)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET IsSubmitted = 1, TransactionDate = @Date, IsManualOverride = 1,
                Amount = COALESCE(CAST(@Amount AS decimal(18, 2)), Amount), UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
            """, new { Id = id, UserId = userId, Date = expectedPayDate, Amount = newAmount });
    }

    public async Task MarkAsUnsubmittedAsync(int id, int userId)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET IsSubmitted = 0, UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
            """, new { Id = id, UserId = userId });
    }

    public async Task MarkAsProcessedAsync(int id, int userId)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET IsProjected = 0, UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
            """, new { Id = id, UserId = userId });
    }

    public async Task InsertManualAsync(CashFlowTransaction t)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            INSERT INTO CashFlowTransactions
                (UserId, BankAccountId, TransactionDate, Description, Amount, Category,
                 ReferenceId, DebtGroupId, IsProjected, IsManualOverride, IsAutoDraft, IsSubmitted,
                 GeneratedByStrategy, TransferId, CreatedAt, UpdatedAt)
            VALUES
                (@UserId, @BankAccountId, @TransactionDate, @Description, @Amount, @Category,
                 NULL, NULL, 1, 0, 0, @IsSubmitted,
                 NULL, @TransferId, GETUTCDATE(), GETUTCDATE())
            """, new
        {
            t.UserId, t.BankAccountId, t.TransactionDate, t.Description,
            t.Amount, Category = (int)t.Category, t.IsSubmitted, t.TransferId
        });
    }

    public async Task DeleteAsync(int id, int userId)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            "DELETE FROM CashFlowTransactions WHERE Id = @Id AND UserId = @UserId",
            new { Id = id, UserId = userId });
    }

    public async Task<IEnumerable<int>> GetProjectedSourceIdsAsync(int userId, TransactionCategory category)
    {
        using var conn = Connect();
        return await conn.QueryAsync<int>("""
            SELECT DISTINCT ReferenceId FROM CashFlowTransactions
            WHERE UserId = @UserId AND Category = @Category
              AND IsProjected = 1 AND ReferenceId IS NOT NULL
            """, new { UserId = userId, Category = (int)category });
    }

    public async Task<IEnumerable<int>> GetProjectedGroupIdsAsync(int userId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<int>("""
            SELECT DISTINCT DebtGroupId FROM CashFlowTransactions
            WHERE UserId = @UserId AND IsProjected = 1 AND DebtGroupId IS NOT NULL
            """, new { UserId = userId });
    }

    public async Task UpdateProjectedAmountsAsync(int referenceId, int userId, TransactionCategory category, decimal newAmount, DateOnly fromDate)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET Amount = @Amount, UpdatedAt = GETUTCDATE()
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId
              AND Category = @Category AND IsProjected = 1 AND IsManualOverride = 0
              AND TransactionDate >= @FromDate
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category, Amount = newAmount, FromDate = fromDate });
    }

    public async Task<bool> HasProjectedForSourceOnDateAsync(int referenceId, int userId, TransactionCategory category, DateOnly date)
    {
        using var conn = Connect();
        var count = await conn.ExecuteScalarAsync<int>("""
            SELECT COUNT(1) FROM CashFlowTransactions
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId
              AND Category = @Category AND IsProjected = 1
              AND TransactionDate = @Date
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category, Date = date });
        return count > 0;
    }

    public async Task InsertScheduledPaymentAsync(CashFlowTransaction t)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            INSERT INTO CashFlowTransactions
                (UserId, BankAccountId, TransactionDate, Description, Amount, Category,
                 ReferenceId, DebtGroupId, BillOccurrenceId, IsProjected, IsManualOverride, IsAutoDraft, IsSubmitted,
                 IsExtraPayment, ExtraPaymentKind, GeneratedByStrategy, CreatedAt, UpdatedAt)
            VALUES
                (@UserId, @BankAccountId, @TransactionDate, @Description, @Amount, @Category,
                 @ReferenceId, NULL, @BillOccurrenceId, 1, 1, @IsAutoDraft, @IsSubmitted,
                 @IsExtraPayment, @ExtraPaymentKind, NULL, GETUTCDATE(), GETUTCDATE())
            """, new
        {
            t.UserId, t.BankAccountId, t.TransactionDate, t.Description,
            t.Amount, Category = (int)t.Category, t.ReferenceId, t.BillOccurrenceId, t.IsAutoDraft, t.IsSubmitted,
            t.IsExtraPayment,
            ExtraPaymentKind = t.IsExtraPayment && t.Category == TransactionCategory.DebtPayment
                ? (int?)(t.ExtraPaymentKind ?? Models.ExtraPaymentKind.Principal) : null
        });
    }

    public async Task<IEnumerable<CashFlowTransaction>> GetProjectedForCategoryAsync(int userId, TransactionCategory category)
    {
        using var conn = Connect();
        return await conn.QueryAsync<CashFlowTransaction>("""
            SELECT * FROM CashFlowTransactions
            WHERE UserId = @UserId AND Category = @Category AND IsProjected = 1
            ORDER BY TransactionDate, Id
            """, new { UserId = userId, Category = (int)category });
    }

    public async Task DeleteManualProjectedOnDateAsync(int referenceId, int userId, TransactionCategory category, DateOnly date)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            DELETE FROM CashFlowTransactions
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId
              AND Category = @Category AND IsProjected = 1 AND IsManualOverride = 1
              AND TransactionDate = @Date
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category, Date = date });
    }

    public async Task<IEnumerable<CashFlowTransaction>> GetPendingBeforeAsync(int userId, DateOnly before)
    {
        using var conn = Connect();
        return await conn.QueryAsync<CashFlowTransaction>("""
            SELECT * FROM CashFlowTransactions
            WHERE UserId = @UserId AND IsProjected = 1 AND TransactionDate < @Before
            ORDER BY TransactionDate, Id
            """, new { UserId = userId, Before = before });
    }

    public async Task SetSubmittedForOccurrenceAsync(int billOccurrenceId, int userId, bool submitted, DateOnly? newDate = null,
        decimal? newPaymentAmount = null)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET IsSubmitted = @Submitted, IsManualOverride = 1,
                TransactionDate = COALESCE(@NewDate, TransactionDate),
                Amount = COALESCE(-CAST(@PaymentAmount AS decimal(18, 2)), Amount), UpdatedAt = GETUTCDATE()
            WHERE BillOccurrenceId = @OccId AND UserId = @UserId AND IsProjected = 1
            """, new { OccId = billOccurrenceId, UserId = userId, Submitted = submitted, NewDate = newDate,
                       PaymentAmount = newPaymentAmount });
    }

    public async Task MoveOccurrencePaymentAsync(int billOccurrenceId, int? billId, int userId, DateOnly oldPayDate,
        DateOnly newPayDate, decimal? newPaymentAmount)
    {
        using var conn = Connect();
        await conn.ExecuteAsync($"""
            UPDATE CashFlowTransactions
            SET TransactionDate = @NewDate, Amount = COALESCE(-CAST(@PaymentAmount AS decimal(18, 2)), Amount),
                IsManualOverride = 1, UpdatedAt = GETUTCDATE()
            WHERE UserId = @UserId AND IsProjected = 1 AND Category = {(int)TransactionCategory.Bill}
              AND (BillOccurrenceId = @OccId
                   OR (@BillId IS NOT NULL AND BillOccurrenceId IS NULL AND ReferenceId = @BillId
                       AND IsManualOverride = 1 AND TransactionDate = @OldDate))
            """, new { OccId = billOccurrenceId, BillId = billId, UserId = userId, OldDate = oldPayDate,
                       NewDate = newPayDate, PaymentAmount = newPaymentAmount });
    }

    public async Task<IEnumerable<CashFlowTransaction>> GetForOccurrenceAsync(int billOccurrenceId, int userId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<CashFlowTransaction>(
            "SELECT * FROM CashFlowTransactions WHERE BillOccurrenceId = @OccId AND UserId = @UserId AND IsProjected = 1 ORDER BY TransactionDate, Id",
            new { OccId = billOccurrenceId, UserId = userId });
    }

    public async Task DeleteForOccurrenceAsync(int billOccurrenceId, int userId)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            "DELETE FROM CashFlowTransactions WHERE BillOccurrenceId = @OccId AND UserId = @UserId AND IsProjected = 1",
            new { OccId = billOccurrenceId, UserId = userId });
    }

    public async Task MarkSubmittedForSourceOnDateAsync(int referenceId, int userId, TransactionCategory category, DateOnly date,
        decimal? newPaymentAmount = null)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET IsSubmitted = 1, Amount = COALESCE(-CAST(@PaymentAmount AS decimal(18, 2)), Amount), UpdatedAt = GETUTCDATE()
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId
              AND Category = @Category AND IsManualOverride = 1 AND IsProjected = 1
              AND TransactionDate = @Date
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category, Date = date,
                       PaymentAmount = newPaymentAmount });
    }

    public async Task DeleteAllProjectedForSourceAsync(int referenceId, int userId, TransactionCategory category)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            DELETE FROM CashFlowTransactions
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId
              AND Category = @Category AND IsProjected = 1
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category });
    }

    public async Task DetachSourceKeepAsManualAsync(int referenceId, int userId, TransactionCategory category)
    {
        using var conn = Connect();
        await conn.ExecuteAsync("""
            UPDATE CashFlowTransactions
            SET ReferenceId = NULL, IsManualOverride = 1, UpdatedAt = GETUTCDATE()
            WHERE ReferenceId = @ReferenceId AND UserId = @UserId
              AND Category = @Category AND IsProjected = 1
            """, new { ReferenceId = referenceId, UserId = userId, Category = (int)category });
    }

    public async Task<int> DeleteOrphanedProjectedTransactionsAsync()
    {
        using var conn = Connect();
        return await conn.ExecuteAsync($"""
            DELETE cft FROM CashFlowTransactions cft
            WHERE {OrphanedProjectedTransactionsWhere}
            """);
    }

    public async Task<int> CountOrphanedProjectedTransactionsAsync()
    {
        using var conn = Connect();
        return await conn.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM CashFlowTransactions cft
            WHERE {OrphanedProjectedTransactionsWhere}
            """);
    }

    /// <summary>Shared criteria for the orphaned-transaction sweep — kept in one place so the dry-run
    /// count (CountOrphanedProjectedTransactionsAsync) can never drift from what actually gets deleted.</summary>
    private static string OrphanedProjectedTransactionsWhere => $"""
        cft.IsProjected = 1
          AND (
            (cft.ReferenceId IS NOT NULL AND cft.Category = {(int)TransactionCategory.DebtPayment} AND NOT EXISTS (SELECT 1 FROM Debts d WHERE d.Id = cft.ReferenceId))
            OR
            (cft.ReferenceId IS NOT NULL AND cft.Category IN ({(int)TransactionCategory.Bill}, {(int)TransactionCategory.CardCharge}) AND NOT EXISTS (SELECT 1 FROM Bills b WHERE b.Id = cft.ReferenceId))
            OR
            (cft.ReferenceId IS NOT NULL AND cft.Category = {(int)TransactionCategory.SetAsideTransfer} AND NOT EXISTS (SELECT 1 FROM Income i WHERE i.Id = cft.ReferenceId))            OR
            NOT EXISTS (SELECT 1 FROM BankAccounts a WHERE a.Id = cft.BankAccountId)
          )
        """;

    public async Task<IEnumerable<CashFlowTransaction>> GetTransferSidesAsync(Guid transferId, int userId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<CashFlowTransaction>(
            "SELECT * FROM CashFlowTransactions WHERE UserId = @UserId AND TransferId = @TransferId",
            new { UserId = userId, TransferId = transferId });
    }

    public async Task<int> RestoreAsync(CashFlowTransaction t)
    {
        using var conn = Connect();
        return await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO CashFlowTransactions
                (UserId, BankAccountId, TransactionDate, Description, Amount, Category, ReferenceId, DebtGroupId,
                 BillOccurrenceId, IsProjected, IsSubmitted, IsManualOverride, IsAutoDraft, IsExtraPayment, ExtraPaymentKind,
                 GeneratedByStrategy, MovedFromAccountId, WasManualBeforeMove, TransferId, CreatedAt, UpdatedAt)
            OUTPUT INSERTED.Id
            VALUES
                (@UserId, @BankAccountId, @TransactionDate, @Description, @Amount, @Category, @ReferenceId, @DebtGroupId,
                 @BillOccurrenceId, @IsProjected, @IsSubmitted, @IsManualOverride, @IsAutoDraft, @IsExtraPayment, @ExtraPaymentKind,
                 @GeneratedByStrategy, @MovedFromAccountId, @WasManualBeforeMove, @TransferId, GETUTCDATE(), GETUTCDATE())
            """, new
            {
                t.UserId, t.BankAccountId, t.TransactionDate, t.Description, t.Amount, Category = (int)t.Category,
                t.ReferenceId, t.DebtGroupId, t.BillOccurrenceId, t.IsProjected, t.IsSubmitted, t.IsManualOverride,
                t.IsAutoDraft, t.IsExtraPayment, t.MovedFromAccountId, t.WasManualBeforeMove, t.TransferId,
                ExtraPaymentKind = t.ExtraPaymentKind.HasValue ? (int?)t.ExtraPaymentKind.Value : null,
                GeneratedByStrategy = t.GeneratedByStrategy.HasValue ? (int?)t.GeneratedByStrategy.Value : null
            });
    }
}
