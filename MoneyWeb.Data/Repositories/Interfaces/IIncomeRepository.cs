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
}
