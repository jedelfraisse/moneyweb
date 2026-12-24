using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Blazor.Services;

/// <summary>
/// Makes a new account: the User row, then the first-time steps (join any pending group invites for the email, link
/// sharing contacts). Used on someone's first sign-in and when an admin invites them, so both get the same set-up.
/// </summary>
public class NewUserProvisioner(
    IUserRepository userRepo,
    IUserGroupRepository userGroupRepo,
    ISharingContactRepository contactRepo)
{
    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public static bool IsValidEmail(string email) =>
        !string.IsNullOrWhiteSpace(email) && email.Contains('@') && email.Length <= 256
        && !email.EndsWith("@" + User.DemoEmailDomain, StringComparison.OrdinalIgnoreCase);

    /// <summary>Creates the account. The email must already be normalized and not in use.</summary>
    public async Task<User> CreateAsync(string email, string? displayName = null, bool isApproved = false)
    {
        var user = new User
        {
            Email = email,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? email : displayName.Trim(),
            IsApproved = isApproved,
            IsAdmin = false,
        };
        user.Id = await userRepo.CreateAsync(user);
        await userGroupRepo.CheckAndJoinPendingInvitesAsync(user.Id, email);
        await contactRepo.LinkUserAsync(email, user.Id);
        return await userRepo.GetByIdAsync(user.Id) ?? user;
    }
}
