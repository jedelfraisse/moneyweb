using Dapper;
using Microsoft.Data.SqlClient;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Repositories;

public class BillRepository(string connectionString) : IBillRepository
{
    private SqlConnection Connect() => new(connectionString);

    public async Task<IEnumerable<Bill>> GetAllAsync(int userId, bool activeOnly = true)
    {
        using var conn = Connect();
        var sql = $"""
            SELECT b.*,
                   ba.Name AS BankAccountName,
                   d.Name AS DebtName,
                   (SELECT MAX(o.DueDate) FROM BillOccurrences o WHERE o.BillId = b.Id AND o.UserId = b.UserId) AS LastOccurrenceDueDate
            FROM Bills b
            LEFT JOIN BankAccounts ba ON ba.Id = b.BankAccountId
            LEFT JOIN Debts d ON d.Id = b.DebtId AND d.UserId = b.UserId
            WHERE b.UserId = @UserId{(activeOnly ? " AND b.IsActive = 1" : "")}
            ORDER BY b.Name
            """;
        return await conn.QueryAsync<Bill>(sql, new { UserId = userId });
    }

    public async Task<Bill?> GetByIdAsync(int id, int userId)
    {
        using var conn = Connect();
        return await conn.QuerySingleOrDefaultAsync<Bill>(
            """
            SELECT b.*, ba.Name AS BankAccountName, d.Name AS DebtName
            FROM Bills b
            LEFT JOIN BankAccounts ba ON ba.Id = b.BankAccountId
            LEFT JOIN Debts d ON d.Id = b.DebtId AND d.UserId = b.UserId
            WHERE b.Id = @Id AND b.UserId = @UserId
            """, new { Id = id, UserId = userId });
    }

    public async Task<int> CreateAsync(Bill bill)
    {
        using var conn = Connect();
        return await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO Bills (UserId, Name, Amount, Frequency, DayDue, AnnualMonth, Category,
                               PaymentMethod, PaymentFlexibility, BankAccountId, DebtId, CardChargesFrom, CardPaidThrough, Notes, IsActive, CreatedAt, UpdatedAt)
            OUTPUT INSERTED.Id
            VALUES (@UserId, @Name, @Amount, @Frequency, @DayDue, @AnnualMonth, @Category,
                    @PaymentMethod, @PaymentFlexibility, @BankAccountId, @DebtId, @CardChargesFrom, @CardPaidThrough, @Notes, @IsActive, GETUTCDATE(), GETUTCDATE())
            """, bill);
    }

    public async Task UpdateAsync(Bill bill)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            """
            UPDATE Bills SET
                Name = @Name, Amount = @Amount, Frequency = @Frequency, DayDue = @DayDue,
                AnnualMonth = @AnnualMonth, Category = @Category, PaymentMethod = @PaymentMethod, PaymentFlexibility = @PaymentFlexibility,
                BankAccountId = @BankAccountId, DebtId = @DebtId, CardChargesFrom = @CardChargesFrom, CardPaidThrough = @CardPaidThrough,
                Notes = @Notes, IsActive = @IsActive,
                UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
            """, bill);
    }

    public async Task DeleteAsync(int id, int userId)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            $"DELETE FROM PaidFromIncomes WHERE ItemType = {(int)PlanItemType.Bill} AND ItemId = @Id AND UserId = @UserId; DELETE FROM BillOccurrences WHERE BillId = @Id AND UserId = @UserId; DELETE FROM Bills WHERE Id = @Id AND UserId = @UserId",
            new { Id = id, UserId = userId });
    }

    // ── Occurrences ───────────────────────────────────────────────────────────

    public async Task<IEnumerable<BillOccurrence>> GetOccurrencesAsync(int billId, int userId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<BillOccurrence>(
            """
            SELECT o.*, b.Name AS BillName
            FROM BillOccurrences o
            LEFT JOIN Bills b ON b.Id = o.BillId
            WHERE o.BillId = @BillId AND o.UserId = @UserId
            ORDER BY o.DueDate DESC
            """, new { BillId = billId, UserId = userId });
    }

    public async Task<IEnumerable<BillOccurrence>> GetUpcomingOccurrencesAsync(int userId, DateOnly from, DateOnly to)
    {
        using var conn = Connect();
        return await conn.QueryAsync<BillOccurrence>(
            """
            SELECT o.*, b.Name AS BillName
            FROM BillOccurrences o
            LEFT JOIN Bills b ON b.Id = o.BillId
            WHERE o.UserId = @UserId AND o.DueDate >= @From AND o.DueDate <= @To
            ORDER BY o.DueDate
            """, new { UserId = userId, From = from, To = to });
    }

    public async Task<IEnumerable<BillOccurrence>> GetOpenOccurrencesAsync(int userId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<BillOccurrence>(
            """
            SELECT o.*, b.Name AS BillName
            FROM BillOccurrences o
            LEFT JOIN Bills b ON b.Id = o.BillId
            WHERE o.UserId = @UserId AND o.Status <> 3
            ORDER BY o.DueDate
            """, new { UserId = userId });
    }

    public async Task<BillOccurrence?> GetOccurrenceByIdAsync(int id, int userId)
    {
        using var conn = Connect();
        return await conn.QuerySingleOrDefaultAsync<BillOccurrence>(
            """
            SELECT o.*, b.Name AS BillName
            FROM BillOccurrences o
            LEFT JOIN Bills b ON b.Id = o.BillId
            WHERE o.Id = @Id AND o.UserId = @UserId
            """, new { Id = id, UserId = userId });
    }

    public async Task<IEnumerable<BillOccurrence>> GetOccurrencesForSinkingFundAsync(int userId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<BillOccurrence>(
            """
            SELECT o.*, b.Name AS BillName
            FROM BillOccurrences o
            LEFT JOIN Bills b ON b.Id = o.BillId
            WHERE o.UserId = @UserId AND o.SinkingFundId IS NOT NULL
            ORDER BY o.DueDate DESC
            """, new { UserId = userId });
    }

    public async Task ConfirmOccurrenceAsync(int id, int userId, decimal amount, DateOnly? paidOn = null)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            $"""
            UPDATE BillOccurrences SET
                Status = {(int)BillOccurrenceStatus.Confirmed}, ActualAmount = COALESCE(ActualAmount, @Amount),
                PaidDate = COALESCE(PaidDate, @PaidOn, SubmittedDate, PlannedPayDate, CAST(GETDATE() AS date)), UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
            """, new { Id = id, UserId = userId, Amount = amount, PaidOn = paidOn });
    }

    public async Task<int> CreateOccurrenceAsync(BillOccurrence occ)
    {
        using var conn = Connect();
        return await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO BillOccurrences
                (BillId, UserId, Name, SinkingFundId, DueDate, EstimatedAmount, ActualAmount, Status, PlannedPayDate, SubmittedDate,
                 PaidDate, InvoiceNumber, Notes, CreatedAt, UpdatedAt)
            OUTPUT INSERTED.Id
            VALUES (@BillId, @UserId, @Name, @SinkingFundId, @DueDate, @EstimatedAmount, @ActualAmount, @Status, @PlannedPayDate, @SubmittedDate,
                    CASE WHEN @Status = 3 THEN COALESCE(@PaidDate, @SubmittedDate, @PlannedPayDate, CAST(GETDATE() AS date)) ELSE @PaidDate END,
                    @InvoiceNumber, @Notes, GETUTCDATE(), GETUTCDATE())
            """, occ);
    }

    public async Task UpdateOccurrenceAsync(BillOccurrence occ)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            """
            UPDATE BillOccurrences SET
                Name = @Name, DueDate = @DueDate, EstimatedAmount = @EstimatedAmount, ActualAmount = @ActualAmount,
                Status = @Status, PlannedPayDate = @PlannedPayDate, SubmittedDate = @SubmittedDate,
                PaidDate = CASE WHEN @Status = 3 THEN COALESCE(@PaidDate, @SubmittedDate, @PlannedPayDate, CAST(GETDATE() AS date)) ELSE NULL END,
                InvoiceNumber = @InvoiceNumber, Notes = @Notes, UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
            """, occ);
    }

    public async Task DeleteOccurrenceAsync(int id, int userId)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            "DELETE FROM BillOccurrences WHERE Id = @Id AND UserId = @UserId",
            new { Id = id, UserId = userId });
    }

    public async Task DeleteOccurrenceByBillAndPayDateAsync(int billId, int userId, DateOnly payDate)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            """
            DELETE FROM BillOccurrences
            WHERE BillId = @BillId AND UserId = @UserId
              AND (PlannedPayDate = @PayDate OR (PlannedPayDate IS NULL AND DueDate = @PayDate))
            """,
            new { BillId = billId, UserId = userId, PayDate = payDate });
    }

    public async Task UpdateOccurrenceStatusByBillAndPayDateAsync(int billId, int userId, DateOnly payDate, BillOccurrenceStatus status, DateOnly? submittedDate, DateOnly? newPlannedPayDate = null, decimal? actualAmount = null)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            """
            UPDATE BillOccurrences SET
                Status = @Status, SubmittedDate = @SubmittedDate,
                PlannedPayDate = COALESCE(@NewPlannedPayDate, PlannedPayDate),
                ActualAmount = COALESCE(CAST(@ActualAmount AS decimal(18, 2)), ActualAmount),
                PaidDate = CASE WHEN @Status = 3 THEN COALESCE(PaidDate, @SubmittedDate, PlannedPayDate, CAST(GETDATE() AS date)) ELSE NULL END,
                UpdatedAt = GETUTCDATE()
            WHERE BillId = @BillId AND UserId = @UserId
              AND (PlannedPayDate = @PayDate OR (PlannedPayDate IS NULL AND DueDate = @PayDate))
            """,
            new { BillId = billId, UserId = userId, PayDate = payDate, Status = status, SubmittedDate = submittedDate, NewPlannedPayDate = newPlannedPayDate, ActualAmount = actualAmount });
    }

    public async Task ConfirmPaymentByBillAndPayDateAsync(int billId, int userId, DateOnly payDate, decimal amount)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            $"""
            UPDATE BillOccurrences SET
                Status = {(int)BillOccurrenceStatus.Confirmed}, ActualAmount = COALESCE(ActualAmount, @Amount),
                PaidDate = COALESCE(PaidDate, @PayDate), UpdatedAt = GETUTCDATE()
            WHERE BillId = @BillId AND UserId = @UserId AND Status <> {(int)BillOccurrenceStatus.Confirmed}
              AND (PlannedPayDate = @PayDate OR (PlannedPayDate IS NULL AND DueDate = @PayDate));

            IF @@ROWCOUNT = 0
                INSERT INTO BillOccurrences
                    (BillId, UserId, DueDate, EstimatedAmount, ActualAmount, Status, PaidDate, CreatedAt, UpdatedAt)
                VALUES (@BillId, @UserId, @PayDate, @Amount, @Amount, {(int)BillOccurrenceStatus.Confirmed}, @PayDate, GETUTCDATE(), GETUTCDATE());
            """,
            new { BillId = billId, UserId = userId, PayDate = payDate, Amount = amount });
    }

    public async Task SetCardPaidThroughAsync(int billId, int userId, DateOnly paidThrough)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            """
            UPDATE Bills SET CardPaidThrough = @PaidThrough, UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId AND (CardPaidThrough IS NULL OR CardPaidThrough < @PaidThrough)
            """, new { Id = billId, UserId = userId, PaidThrough = paidThrough });
    }

    public async Task<IEnumerable<int>> GetOpenOccurrenceIdsMissingCashFlowAsync(int userId)
    {
        using var conn = Connect();
        return await conn.QueryAsync<int>(
            $"""
            SELECT o.Id
            FROM BillOccurrences o
            WHERE o.UserId = @UserId AND o.Status <> {(int)BillOccurrenceStatus.Confirmed}
              -- Bills charged to a card have no bank cash flow of their own, so nothing is missing.
              AND NOT EXISTS (SELECT 1 FROM Bills b WHERE b.Id = o.BillId AND b.UserId = o.UserId AND b.DebtId IS NOT NULL)
              AND NOT EXISTS (
                SELECT 1 FROM CashFlowTransactions c
                WHERE c.UserId = o.UserId AND c.Category = {(int)TransactionCategory.Bill}
                  AND (c.BillOccurrenceId = o.Id
                       OR (c.ReferenceId = o.BillId AND c.TransactionDate = ISNULL(o.PlannedPayDate, o.DueDate))))
            """, new { UserId = userId });
    }

    public async Task RestoreCardPaidThroughAsync(int billId, int userId, DateOnly? expectedCurrent, DateOnly? previous)
    {
        using var conn = Connect();
        await conn.ExecuteAsync(
            """
            UPDATE Bills SET CardPaidThrough = @Previous, UpdatedAt = GETUTCDATE()
            WHERE Id = @Id AND UserId = @UserId
              AND (CardPaidThrough = @Expected OR (CardPaidThrough IS NULL AND @Expected IS NULL))
            """, new { Id = billId, UserId = userId, Expected = expectedCurrent, Previous = previous });
    }
}
