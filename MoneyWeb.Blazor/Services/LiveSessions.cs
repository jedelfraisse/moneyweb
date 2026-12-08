using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MoneyWeb.Blazor.Services;

/// <summary>
/// One browser on the site, signed in or not: what the admin "Live sessions" page lists. A small session cookie
/// (<see cref="LiveSessions.CookieName"/>: a random id, nothing else) ties together the pages a browser opens before
/// and after sign-in; every open tab also holds a Blazor (SignalR) circuit, which is how we know it's here right now.
/// </summary>
public sealed class LiveVisitor
{
    public required string Id { get; init; }
    public DateTime FirstSeenUtc { get; init; }
    public DateTime LastSeenUtc { get; internal set; }
    public string? Ip { get; internal set; }
    public string UserAgent { get; internal set; } = string.Empty;
    public string? Path { get; internal set; }
    public int PageViews { get; internal set; }
    public int? UserId { get; internal set; }
    public string? UserName { get; internal set; }
    public string? UserEmail { get; internal set; }
    public bool InDemo { get; internal set; }

    internal readonly HashSet<string> Circuits = [];

    /// <summary>Open tabs (live SignalR circuits) right now.</summary>
    public int OpenTabs { get { lock (Circuits) return Circuits.Count; } }

    public bool IsOnline => OpenTabs > 0;
    public string Browser => LiveSessions.DescribeBrowser(UserAgent);
    public string Device => LiveSessions.DescribeDevice(UserAgent);
    public bool IsBot => LiveSessions.LooksLikeBot(UserAgent);
}

/// <summary>
/// Who is on the site right now. In memory only: a restart or deploy clears it, and a browser that has had no open
/// tab for <see cref="ForgetAfter"/> is dropped. Nothing here is written to the database.
/// </summary>
public class LiveSessions(TimeProvider clock)
{
    public const string CookieName = "mw_v";
    public static readonly TimeSpan ForgetAfter = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, LiveVisitor> _visitors = new();
    private readonly ConcurrentDictionary<string, string> _circuitToVisitor = new();

    /// <summary>A full page request or an enhanced navigation (both ask for text/html). Gives the browser its
    /// session cookie if it has none, and notes the page. Call before the response starts.</summary>
    public void SeenPage(HttpContext http)
    {
        if (!IsPageRequest(http.Request)) return;

        var id = http.Request.Cookies[CookieName];
        if (!IsValidId(id))
        {
            id = NewId();
            http.Response.Cookies.Append(CookieName, id, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                IsEssential = true,   // no expiry: a session cookie, gone when the browser closes
            });
        }

        var v = Touch(id!, http);
        lock (v.Circuits)
        {
            v.Path = http.Request.Path + http.Request.QueryString;
            v.PageViews++;
        }
    }

    /// <summary>A tab connected its circuit. The SignalR request carries the same cookie, IP and browser.</summary>
    public void CircuitUp(string circuitId, HttpContext? http)
    {
        var id = http?.Request.Cookies[CookieName];
        if (!IsValidId(id)) id = "c-" + circuitId[..Math.Min(12, circuitId.Length)];   // cookies blocked
        var v = Touch(id!, http);
        lock (v.Circuits) v.Circuits.Add(circuitId);
        _circuitToVisitor[circuitId] = v.Id;
    }

    public void CircuitDown(string circuitId)
    {
        if (!_circuitToVisitor.TryRemove(circuitId, out var visitorId)) return;
        if (_visitors.TryGetValue(visitorId, out var v))
            lock (v.Circuits)
            {
                v.Circuits.Remove(circuitId);
                v.LastSeenUtc = clock.GetUtcNow().UtcDateTime;
            }
    }

    /// <summary>Everyone seen in the last <see cref="ForgetAfter"/>, online first, then most recent.</summary>
    public IReadOnlyList<LiveVisitor> Snapshot()
    {
        var cutoff = clock.GetUtcNow().UtcDateTime - ForgetAfter;
        foreach (var (key, v) in _visitors)
            if (!v.IsOnline && v.LastSeenUtc < cutoff)
                _visitors.TryRemove(key, out _);

        return _visitors.Values
            .OrderByDescending(v => v.IsOnline)
            .ThenByDescending(v => v.LastSeenUtc)
            .ToList();
    }

    private LiveVisitor Touch(string id, HttpContext? http)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var v = _visitors.GetOrAdd(id, key => new LiveVisitor { Id = key, FirstSeenUtc = now });
        lock (v.Circuits)
        {
            v.LastSeenUtc = now;
            if (http is null) return v;

            if (http.Connection.RemoteIpAddress is { } ip)
                v.Ip = (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
            var ua = http.Request.Headers.UserAgent.ToString();
            if (!string.IsNullOrEmpty(ua)) v.UserAgent = ua.Length > 400 ? ua[..400] : ua;

            var user = http.User;
            if (user.Identity?.IsAuthenticated == true && int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                v.UserId = userId;
                v.UserName = user.FindFirstValue(ClaimTypes.Name);
                v.UserEmail = user.FindFirstValue(ClaimTypes.Email);
                v.InDemo = user.HasClaim(c => c.Type == CurrentUserService.DemoClaim);
            }
            else
            {
                // Signed out in this browser: keep the same visitor, but no longer show a name.
                v.UserId = null;
                v.UserName = v.UserEmail = null;
                v.InDemo = false;
            }
        }
        return v;
    }

    private static bool IsPageRequest(HttpRequest r) =>
        HttpMethods.IsGet(r.Method)
        && r.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase)
        && !r.Path.StartsWithSegments("/_blazor")
        && !r.Path.StartsWithSegments("/_framework")
        && !r.Path.StartsWithSegments("/health");

    private static string NewId() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool IsValidId(string? id) =>
        id is { Length: 16 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    // A rough, readable label; the full User-Agent is on the page for anything unusual.
    public static string DescribeBrowser(string ua) => ua switch
    {
        "" => "Unknown",
        _ when ua.Contains("Edg/") => "Edge",
        _ when ua.Contains("OPR/") => "Opera",
        _ when ua.Contains("SamsungBrowser/") => "Samsung Internet",
        _ when ua.Contains("Firefox/") || ua.Contains("FxiOS/") => "Firefox",
        _ when ua.Contains("CriOS/") || ua.Contains("Chrome/") => "Chrome",
        _ when ua.Contains("Safari/") => "Safari",
        _ when LooksLikeBot(ua) => "Bot or script",
        _ => "Other",
    };

    public static string DescribeDevice(string ua) => ua switch
    {
        "" => "",
        _ when ua.Contains("iPhone") => "iPhone",
        _ when ua.Contains("iPad") => "iPad",
        _ when ua.Contains("Android") => ua.Contains("Mobile") ? "Android phone" : "Android tablet",
        _ when ua.Contains("Windows") => "Windows",
        _ when ua.Contains("Mac OS X") || ua.Contains("Macintosh") => "Mac",
        _ when ua.Contains("CrOS") => "Chromebook",
        _ when ua.Contains("Linux") => "Linux",
        _ => "",
    };

    private static readonly Regex BotPattern =
        new(@"bot|crawl|spider|slurp|curl|wget|python|go-http|httpclient|headless|monitor", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool LooksLikeBot(string ua) => ua.Length == 0 || BotPattern.IsMatch(ua);

    /// <summary>Private and loopback addresses (dev, the server itself) have no public location to look up.</summary>
    public static bool IsPublicIp(string? ip)
    {
        if (!IPAddress.TryParse(ip, out var a) || IPAddress.IsLoopback(a)) return false;
        if (a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6UniqueLocal) return false;
        var b = a.GetAddressBytes();
        if (b.Length != 4) return true;
        return !(b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                 || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127));
    }
}
