using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace MoneyWeb.Blazor.Services;

// Graceful publish (docs/deploy/graceful-publish.md): before a deploy takes the site offline, it announces the
// update. Every open page shows a countdown banner (UpdateNoticeBanner), and the deploy waits the warning out only
// when someone has the site open.

/// <summary>"An update is coming": in memory and per process, so the restart the publish causes clears it.</summary>
public class UpdateNotice(TimeProvider clock)
{
    /// <summary>A notice this far past due means the deploy announced an update and never took the site offline
    /// (failed build, cancelled run): stop showing it.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);
    public const int MaxWarningSeconds = 900;
    public const int DefaultWarningSeconds = 30;

    private DateTimeOffset? _offlineAt;

    public event Action? Changed;

    public DateTimeOffset? OfflineAt =>
        _offlineAt is { } at && clock.GetUtcNow() <= at + StaleAfter ? at : null;

    public DateTimeOffset Now => clock.GetUtcNow();

    public void Announce(TimeSpan untilOffline)
    {
        _offlineAt = clock.GetUtcNow() + untilOffline;
        Changed?.Invoke();
    }

    /// <summary>The banner never promises a countdown the deploy won't wait for: nobody connected means "now".</summary>
    public static TimeSpan WarningFor(int connected, int requestedSeconds) =>
        connected > 0 ? TimeSpan.FromSeconds(Math.Clamp(requestedSeconds, 0, MaxWarningSeconds)) : TimeSpan.Zero;
}

/// <summary>Which circuits (open browser tabs) belong to which signed-in user, so the deploy can ask "is anyone
/// here?" before deciding whether to wait.</summary>
public class ActiveCircuitTracker
{
    private readonly ConcurrentDictionary<string, string?> _circuits = new();

    public void Set(string circuitId, string? userId) => _circuits[circuitId] = userId;
    public void Remove(string circuitId) => _circuits.TryRemove(circuitId, out _);

    /// <summary>Everyone with the site open: each signed-in person once (however many tabs), plus each anonymous
    /// tab (e.g. the sign-in page). Admins count too, so a deploy always gives whoever is here a moment.</summary>
    public int ConnectedCount() =>
        _circuits.Values.Where(id => !string.IsNullOrEmpty(id)).Distinct().Count()
        + _circuits.Values.Count(string.IsNullOrEmpty);
}

public class TrackingCircuitHandler(ActiveCircuitTracker tracker, AuthenticationStateProvider auth,
    LiveSessions live, IHttpContextAccessor http) : CircuitHandler
{
    public override async Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        string? userId = null;
        try
        {
            var state = await auth.GetAuthenticationStateAsync();
            userId = state.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        }
        catch (InvalidOperationException)
        {
            // No auth state on this circuit yet: count it as anonymous.
        }
        tracker.Set(circuit.Id, userId);
        // The SignalR connection's own request: same cookie, IP and browser as the page (admin Live sessions).
        live.CircuitUp(circuit.Id, http.HttpContext);
    }

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        tracker.Remove(circuit.Id);
        live.CircuitDown(circuit.Id);
        return Task.CompletedTask;
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        tracker.Remove(circuit.Id);
        live.CircuitDown(circuit.Id);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Who may announce an update. The deploy runs on GitHub, not the server, so it proves it's allowed by first
/// uploading a random one-time token over FTPS (only someone with the FTP login can), then sending the same token in
/// a header. The file sits in the content root, which ASP.NET Core never serves; it must be fresh and is deleted once
/// used. Anything else gets a 404, so nobody else can put banners on people's screens.
/// </summary>
public class UpdateNoticeGate(IWebHostEnvironment env, TimeProvider clock)
{
    public const string TokenFileName = "update-notice.token";
    public const string HeaderName = "X-Update-Token";
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(15);
    private const int MinTokenLength = 32;

    public string TokenPath => Path.Combine(env.ContentRootPath, TokenFileName);

    public bool TryConsume(string? presented)
    {
        var path = TokenPath;
        if (string.IsNullOrEmpty(presented) || !File.Exists(path))
            return false;

        try
        {
            var age = clock.GetUtcNow() - File.GetLastWriteTimeUtc(path);
            var expected = File.ReadAllText(path).Trim();
            File.Delete(path);

            if (age > TokenLifetime || expected.Length < MinTokenLength)
                return false;

            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(presented.Trim()));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
