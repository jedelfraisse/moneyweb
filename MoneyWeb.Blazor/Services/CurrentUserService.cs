using System.Security.Claims;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Blazor.Services;

/// <summary>
/// Resolves the current authenticated user from the database by the user-id claim on the
/// signed-in cookie principal. Scoped per-circuit — safe to cache within a single connection.
/// User provisioning/first-login setup happens once, at login time, in PasswordlessAuthService —
/// by the time this runs, the User row already exists.
///
/// Demo profiles (#110): when an admin opens a demo, the cookie also carries <see cref="DemoClaim"/>. Then
/// <see cref="GetCurrentUserAsync"/> returns the demo profile, so every page shows its data, as long as the signed-in
/// user is still an admin and owns that demo. <see cref="GetSignedInUserAsync"/> always returns the real person.
/// </summary>
public class CurrentUserService(IUserRepository userRepo, IHttpContextAccessor httpContextAccessor)
{
    /// <summary>Cookie claim holding the id of the demo profile an admin is viewing.</summary>
    public const string DemoClaim = "moneyweb:demo";

    private User? _cached;
    private User? _signedIn;
    private bool _resolved;

    /// <summary>The user whose data the pages show: the demo profile while an admin is viewing one, else the signed-in user.</summary>
    public async Task<User?> GetCurrentUserAsync()
    {
        await ResolveAsync();
        return _cached;
    }

    /// <summary>The person actually signed in, even while they're viewing a demo.</summary>
    public async Task<User?> GetSignedInUserAsync()
    {
        await ResolveAsync();
        return _signedIn;
    }

    /// <summary>The demo profile being viewed, or null.</summary>
    public async Task<User?> GetActiveDemoAsync()
    {
        await ResolveAsync();
        return _cached is { IsDemo: true } demo && _signedIn is not null && demo.Id != _signedIn.Id ? demo : null;
    }

    private async Task ResolveAsync()
    {
        if (_resolved) return;

        var principal = httpContextAccessor.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated != true) return;

        var userIdClaim = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out var userId)) return;

        _signedIn = await userRepo.GetByIdAsync(userId);
        _cached = _signedIn;
        _resolved = true;

        if (_signedIn is { IsAdmin: true } admin
            && int.TryParse(principal.FindFirstValue(DemoClaim), out var demoId)
            && await userRepo.GetByIdAsync(demoId) is { IsDemo: true } demo
            && demo.DemoOwnerUserId == admin.Id)
            _cached = demo;
    }

    public void Invalidate()
    {
        _cached = null;
        _signedIn = null;
        _resolved = false;
    }
}
