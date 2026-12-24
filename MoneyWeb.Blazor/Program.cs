using Delfraisse.Mail;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using MoneyWeb.Data;
using MoneyWeb.Blazor.Auth;
using MoneyWeb.Blazor.Components;
using MoneyWeb.Blazor.Services;
using MoneyWeb.Blazor.Services.Email;
using Sqids;

var builder = WebApplication.CreateBuilder(args);

// Self-hosted passwordless authentication (magic link + one-time code) with a
// persistent 30-day sliding-expiration cookie — replaces Entra External ID (CIAM).
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.LoginPath = "/login";
        options.LogoutPath = "/auth/logout";
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Cookie.Name = "MoneyWeb.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        // Dev's default launch profile is plain HTTP (localhost:5233) — a Secure-always
        // cookie wouldn't be set there. Relax only in Development.
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
    });

builder.Services.AddAuthorization();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUserService>();
builder.Services.AddScoped<PasswordlessAuthService>();
builder.Services.AddScoped<ApprovalEmailService>();
builder.Services.AddScoped<NewUserProvisioner>();
builder.Services.AddScoped<InviteService>();
builder.Services.AddScoped<LoanInterestService>();
builder.Services.AddHostedService<InterestAccrualBackgroundService>();

// Email: the shared mail package (SharedCode's Delfraisse.Mail), the same rules as every Delfraisse site. The account
// and its encrypted password are kept in the MailSettings table and edited on Admin → Email (or /email-repair);
// appsettings' "Smtp" section is only the starting point, copied in once at startup (LegacyMailImport). Development
// never sends: the sign-in code and link are shown on the sign-in page (DevMailbox) and at /dev/sent-mail.
builder.Services.AddSingleton<DevMailbox>();
builder.Services.AddDelfraisseMail<MailSettingsStorage>(LegacyMailImport.FromConfig(builder.Configuration));
builder.Services.AddScoped<IBounceHandler, SignInBounceHandler>();

// Sqids — obfuscates sequential integer IDs in URLs
builder.Services.AddSingleton(new SqidsEncoder<int>(new SqidsOptions
{
    Alphabet = builder.Configuration["Sqids:Alphabet"]
        ?? "kLpQ7mR3nXv8wfYaZbTuGcHjEd2Oi9NgCeM6hAoB5sItJ1KDy4PUz0VlFrxWSq",
    MinLength = int.TryParse(builder.Configuration["Sqids:MinLength"], out var sqidsMinLen)
        ? sqidsMinLen : 5
}));

// Graceful publish: the deploy announces an update, open pages show a countdown, and the deploy waits only when
// someone is connected. See docs/deploy/graceful-publish.md.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<UpdateNotice>();
builder.Services.AddSingleton<ActiveCircuitTracker>();
// Admin "Live sessions": who has the site open right now (in memory only).
builder.Services.AddSingleton<LiveSessions>();
builder.Services.AddHttpClient(nameof(IpLocations));
builder.Services.AddSingleton<IpLocations>();
builder.Services.AddSingleton<UpdateNoticeGate>();

// Help section: Markdown articles in MoneyWeb.Blazor/Help, rendered once at startup.
builder.Services.AddSingleton<HelpArticles>();
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, TrackingCircuitHandler>();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var connectionString = builder.Configuration.GetConnectionString("moneyweb")
    ?? throw new InvalidOperationException("Connection string 'moneyweb' not found.");

builder.Services.AddMoneyWebData(connectionString);

// Persist Data Protection keys (which encrypt the auth cookie) to SQL. Otherwise the shared IIS host
// keeps them in memory and regenerates them on every app-pool recycle or deploy, silently logging
// everyone out well before the 30-day cookie expiry.
builder.Services.AddDataProtection()
    .SetApplicationName("MoneyWeb")
    .Services.Configure<KeyManagementOptions>(o =>
        o.XmlRepository = new SqlDataProtectionKeyRepository(connectionString));

var app = builder.Build();

// Apply any pending FluentMigrator migrations at startup
app.Services.ApplyMigrations();

// The mail account from appsettings ("Smtp") moves into the shared mail settings once. A failure here only means
// it's set on Admin → Email instead; it must not stop the site.
try
{
    await using var mailScope = app.Services.CreateAsyncScope();
    await LegacyMailImport.RunAsync(mailScope.ServiceProvider, app.Logger);
}
catch (Exception ex)
{
    app.Logger.LogError(ex, "Couldn't move the mail account from appsettings; set it on Admin → Email.");
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

// Live sessions: each page request (full load or enhanced navigation) gets the small session cookie and updates the
// visitor's current page. Static files and the SignalR connection are skipped here.
app.Use((context, next) =>
{
    context.RequestServices.GetRequiredService<LiveSessions>().SeenPage(context);
    return next(context);
});

app.UseAntiforgery();

app.MapStaticAssets();
app.MapAuthEndpoints();
app.MapDemoEndpoints();

// The deploy polls /health after the upload (which is also what starts the app under IIS and runs migrations), and so
// do the offline and reconnect pages. It only says "OK" — no details.
app.MapGet("/health", () => Results.Text("OK")).AllowAnonymous();

// The deploy announces an update: every open page shows the countdown banner, and the reply is how many people have
// the site open, so the deploy only waits out the warning when someone is here. The caller proves it has the FTP
// login via UpdateNoticeGate; anyone else gets a 404. A plain number + CRLF so a script can read it.
app.MapPost("/maintenance/update-notice", (HttpContext context, int? seconds, UpdateNoticeGate gate, UpdateNotice notice,
    ActiveCircuitTracker tracker) =>
{
    if (!gate.TryConsume(context.Request.Headers[UpdateNoticeGate.HeaderName]))
    {
        // A bare 404, as if nothing were here (not re-run through the not-found page).
        if (context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
        return Results.NotFound();
    }
    var connected = tracker.ConnectedCount();
    notice.Announce(UpdateNotice.WarningFor(connected, seconds ?? UpdateNotice.DefaultWarningSeconds));
    context.Response.Headers.CacheControl = "no-store";
    return Results.Text(connected + "\r\n", "text/plain");
}).AllowAnonymous().DisableAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
