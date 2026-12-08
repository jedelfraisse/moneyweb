using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Repositories.Interfaces;

public interface IUserRepository
{
    /// <summary>Legacy lookup by the old Entra identity anchor — kept for historical/diagnostic use only.</summary>
    Task<User?> GetByEntraObjectIdAsync(string entraObjectId);
    Task<User?> GetByEmailAsync(string email);
    Task<User?> GetByIdAsync(int id);
    /// <summary>Real users only — demo profiles are left out of user lists and stats.</summary>
    Task<IEnumerable<User>> GetAllAsync();
    Task<int> CreateAsync(User user);
    Task UpdateAsync(User user);
    /// <summary>Set (or clear) the account the dashboard's daily balance chart opens on.</summary>
    Task SetDashboardAccountAsync(int userId, int? bankAccountId);
    /// <summary>Deletes every row the user owns, then the user.</summary>
    Task DeleteUserDataAsync(int userId);
    /// <summary>Deletes every row the user owns but keeps the user (a demo profile being rebuilt).</summary>
    Task ClearUserDataAsync(int userId);

    /// <summary>A new demo profile owned by <paramref name="ownerUserId"/>; returns its id.</summary>
    Task<int> CreateDemoAsync(int ownerUserId, string name);
    /// <summary>The demo profiles an admin owns, oldest first.</summary>
    Task<IEnumerable<User>> GetDemosAsync(int ownerUserId);
}
