using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Repositories.Interfaces;

public interface IIncomeRepository
{
    Task<IEnumerable<Income>> GetAllAsync(int userId, bool activeOnly = true);
    Task<Income?> GetByIdAsync(int id, int userId);
    Task<int> CreateAsync(Income income);
    Task UpdateAsync(Income income);
    Task DeleteAsync(int id, int userId);
    Task AdvanceNextPaymentAsync(int id, int userId);
    Task AdvanceNextPaymentFromAsync(int id, int userId, DateOnly occurrenceDate);
    Task<IEnumerable<Income>> GetSharedWithMeAsync(int userId);

    /// <summary>Undo: set NextPaymentDate back to <paramref name="previous"/>, only if it's still <paramref name="expectedCurrent"/>.</summary>
    Task RestoreNextPaymentAsync(int id, int userId, DateOnly expectedCurrent, DateOnly previous);

    /// <summary>Every bill, debt and sinking fund → income choice the user has made for the paycheck plan.</summary>
    Task<IEnumerable<PaidFromIncome>> GetPaidFromAsync(int userId);

    /// <summary>The incomes chosen to pay one item. Empty: every paycheck.</summary>
    Task<IReadOnlyList<int>> GetPaidFromAsync(int userId, PlanItemType itemType, int itemId);

    /// <summary>Replaces the incomes chosen to pay one item (none = every paycheck), keeping the percent of any that stay.</summary>
    Task SetPaidFromAsync(int userId, PlanItemType itemType, int itemId, IEnumerable<int> incomeIds);
}
