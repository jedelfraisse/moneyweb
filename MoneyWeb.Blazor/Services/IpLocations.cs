using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace MoneyWeb.Blazor.Services;

/// <summary>Where an IP address is, roughly: the city or region its internet provider places it in.</summary>
public record IpLocation(string? City, string? Region, string? CountryCode, string? Isp)
{
    public string Place => string.Join(", ", new[] { City, Region, CountryCode }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>
/// Looks up IP addresses with ipwho.is (free, HTTPS, no key). Only the admin Live sessions page asks, and only for
/// public addresses on screen, so visitors' addresses are sent out only while an admin is watching. Answers are kept
/// in memory for a day (failures for ten minutes), so each address is looked up at most about once a day.
/// </summary>
public class IpLocations(IHttpClientFactory httpFactory, ILogger<IpLocations> log, TimeProvider clock)
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(1);
    private static readonly TimeSpan RetryFailuresAfter = TimeSpan.FromMinutes(10);
    private const int MaxCached = 2000;

    private readonly ConcurrentDictionary<string, (IpLocation? Location, DateTimeOffset Expires)> _cache = new();
    private readonly ConcurrentDictionary<string, Task> _inFlight = new();
    private readonly SemaphoreSlim _gate = new(2);   // a couple at a time, to be polite to the free service

    /// <summary>The cached answer, or null (not looked up yet, still looking, private address, or not found).</summary>
    public IpLocation? Get(string? ip) =>
        ip is not null && _cache.TryGetValue(ip, out var hit) && hit.Expires > clock.GetUtcNow() ? hit.Location : null;

    /// <summary>Starts lookups for any of these addresses not already known. Returns once they finish, so the caller
    /// can refresh; never throws.</summary>
    public async Task LookUpAsync(IEnumerable<string?> ips)
    {
        var now = clock.GetUtcNow();
        var tasks = ips
            .Where(LiveSessions.IsPublicIp)
            .Select(ip => ip!)
            .Distinct()
            .Where(ip => !(_cache.TryGetValue(ip, out var hit) && hit.Expires > now))
            .Select(ip => _inFlight.GetOrAdd(ip, key => FetchAsync(key)))
            .ToList();
        if (tasks.Count > 0) await Task.WhenAll(tasks);
    }

    private async Task FetchAsync(string ip)
    {
        IpLocation? location = null;
        await _gate.WaitAsync();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var http = httpFactory.CreateClient(nameof(IpLocations));
            var reply = await http.GetFromJsonAsync<WhoIsReply>($"https://ipwho.is/{Uri.EscapeDataString(ip)}", cts.Token);
            if (reply is { Success: true })
                location = new IpLocation(reply.City, reply.Region, reply.CountryCode, reply.Connection?.Isp ?? reply.Connection?.Org);
            else
                log.LogInformation("ipwho.is had no location for an address: {Message}", reply?.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogInformation("IP location lookup failed: {Error}", ex.Message);
        }
        finally
        {
            _gate.Release();
            if (_cache.Count >= MaxCached)
                foreach (var key in _cache.Where(kv => kv.Value.Expires <= clock.GetUtcNow()).Select(kv => kv.Key).ToList())
                    _cache.TryRemove(key, out _);
            _cache[ip] = (location, clock.GetUtcNow() + (location is null ? RetryFailuresAfter : KeepFor));
            _inFlight.TryRemove(ip, out _);
        }
    }

    private sealed class WhoIsReply
    {
        [JsonPropertyName("success")] public bool Success { get; set; }
        [JsonPropertyName("message")] public string? Message { get; set; }
        [JsonPropertyName("city")] public string? City { get; set; }
        [JsonPropertyName("region")] public string? Region { get; set; }
        [JsonPropertyName("country_code")] public string? CountryCode { get; set; }
        [JsonPropertyName("connection")] public WhoIsConnection? Connection { get; set; }
    }

    private sealed class WhoIsConnection
    {
        [JsonPropertyName("isp")] public string? Isp { get; set; }
        [JsonPropertyName("org")] public string? Org { get; set; }
    }
}
