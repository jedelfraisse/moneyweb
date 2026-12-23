namespace MoneyWeb.Blazor.Services.Email;

/// <summary>
/// Caps how many sign-in emails the site will send: per address, per visitor IP, and for the whole site
/// (same limits as delfraisse.com and Central Portal). Without these a script could ask for codes for thousands
/// of addresses and the site would mail every one, which is what gets a mailbox blocked by the host. The
/// 30-second wait per address is PasswordlessAuthService's ResendThrottle. Held in memory: a restart resets the
/// counts, which is fine for a safety cap.
/// </summary>
public sealed class SignInSendLimiter(TimeProvider clock, ILogger<SignInSendLimiter> logger)
{
    public const int PerAddressPerHour = 5;
    public const int PerIpPerHour = 20;
    public const int SiteWidePerHour = 60;
    public const int SiteWidePerDay = 300;

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _byAddress = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<DateTimeOffset>> _byIp = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<DateTimeOffset> _site = new();

    /// <summary>True and counted when one more email to this address from this IP is within every limit; false
    /// (and nothing counted) otherwise.</summary>
    public bool TryAcquire(string email, string? ip)
    {
        var now = clock.GetUtcNow();
        ip = string.IsNullOrWhiteSpace(ip) ? "unknown" : ip;

        lock (_lock)
        {
            Trim(_site, now - Day);
            var siteLastHour = _site.Count(t => t > now - Hour);
            if (siteLastHour >= SiteWidePerHour || _site.Count >= SiteWidePerDay)
            {
                logger.LogWarning("Site-wide sign-in email limit reached ({Hour} in the last hour, {Day} today); refusing to send", siteLastHour, _site.Count);
                return false;
            }

            var address = Get(_byAddress, email, now - Hour);
            if (address.Count >= PerAddressPerHour)
            {
                logger.LogWarning("Sign-in email limit reached for one address; refusing to send");
                return false;
            }

            var fromIp = Get(_byIp, ip, now - Hour);
            if (fromIp.Count >= PerIpPerHour)
            {
                logger.LogWarning("Sign-in email limit reached for IP {Ip}; refusing to send", ip);
                return false;
            }

            address.Enqueue(now);
            fromIp.Enqueue(now);
            _site.Enqueue(now);
            Prune(_byAddress, now - Hour);
            Prune(_byIp, now - Hour);
            return true;
        }
    }

    private static Queue<DateTimeOffset> Get(Dictionary<string, Queue<DateTimeOffset>> map, string key, DateTimeOffset cutoff)
    {
        if (!map.TryGetValue(key, out var q))
            map[key] = q = new Queue<DateTimeOffset>();
        Trim(q, cutoff);
        return q;
    }

    private static void Trim(Queue<DateTimeOffset> q, DateTimeOffset cutoff)
    {
        while (q.Count > 0 && q.Peek() <= cutoff)
            q.Dequeue();
    }

    // Drop keys with nothing left in the window so the maps don't grow forever.
    private static void Prune(Dictionary<string, Queue<DateTimeOffset>> map, DateTimeOffset cutoff)
    {
        if (map.Count < 1000)
            return;
        foreach (var key in map.Keys.ToList())
        {
            Trim(map[key], cutoff);
            if (map[key].Count == 0)
                map.Remove(key);
        }
    }
}
