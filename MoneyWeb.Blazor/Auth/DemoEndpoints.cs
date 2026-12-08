using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using MoneyWeb.Blazor.Services;
using MoneyWeb.Data.Repositories.Interfaces;
using Sqids;

namespace MoneyWeb.Blazor.Auth;

/// <summary>
/// Opening and leaving a demo profile (#110). Like sign-in, this re-issues the auth cookie, so it needs a plain HTTP
/// request: the cookie gets (or loses) the <see cref="CurrentUserService.DemoClaim"/> claim. Both are POSTs from forms
/// with an antiforgery token, and opening checks again that the signed-in user is an admin who owns the demo.
/// </summary>
public static class DemoEndpoints
{
    public static void MapDemoEndpoints(this WebApplication app)
    {
        app.MapPost("/demo/open", async (HttpContext http, IAntiforgery antiforgery, IUserRepository users, SqidsEncoder<int> sqids) =>
        {
            if (!await IsValidAsync(http, antiforgery)) return Results.BadRequest();
            var admin = await SignedInAsync(http, users);
            if (admin is not { IsAdmin: true }) return Results.Forbid();

            var form = await http.Request.ReadFormAsync();
            var demoId = sqids.Decode(form["demo"].ToString()).FirstOrDefault();
            if (await users.GetByIdAsync(demoId) is not { IsDemo: true } demo || demo.DemoOwnerUserId != admin.Id)
                return Results.LocalRedirect("/admin/demos");

            var principal = PasswordlessAuthService.BuildPrincipal(admin);
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(CurrentUserService.DemoClaim, demo.Id.ToString()));
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal,
                new AuthenticationProperties { IsPersistent = true });
            return Results.LocalRedirect("/");
        }).RequireAuthorization();

        app.MapPost("/demo/exit", async (HttpContext http, IAntiforgery antiforgery, IUserRepository users) =>
        {
            if (!await IsValidAsync(http, antiforgery)) return Results.BadRequest();
            var user = await SignedInAsync(http, users);
            if (user is null) return Results.LocalRedirect("/");

            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                PasswordlessAuthService.BuildPrincipal(user), new AuthenticationProperties { IsPersistent = true });
            return Results.LocalRedirect("/admin/demos");
        }).RequireAuthorization();
    }

    private static async Task<MoneyWeb.Data.Models.User?> SignedInAsync(HttpContext http, IUserRepository users) =>
        int.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? await users.GetByIdAsync(id) : null;

    private static async Task<bool> IsValidAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(http); return true; }
        catch (AntiforgeryValidationException) { return false; }
    }
}
