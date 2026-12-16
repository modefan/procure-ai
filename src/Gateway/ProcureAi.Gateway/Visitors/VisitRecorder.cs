using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using ProcureAi.Gateway.Bff;
using ProcureAi.Gateway.Configuration;
using StackExchange.Redis;

namespace ProcureAi.Gateway.Visitors;

/// <summary>A visit as the request showed it. Holds the address, so it stays in memory and is never logged.</summary>
public sealed record SeenVisit(IPAddress? Address, string UserAgent, string Referrer, string LandingPage, string? DemoRole, bool Automated);

/// <summary>The report to Access (<c>POST internal/visits</c>): no address.</summary>
public sealed record VisitReport(
    string Visitor, string Country, string City, string Network, string Referrer, string Device, string Browser, string LandingPage,
    string? DemoRole, bool LikelyBot);

public interface IVisitsClient
{
    Task SendAsync(VisitReport report, CancellationToken cancellationToken);
}

/// <summary>The gateway's call to Access as its service client; nobody is the caller, so it names no user or tenant.</summary>
public sealed class VisitsClient(HttpClient http) : IVisitsClient
{
    public async Task SendAsync(VisitReport report, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("api/v1/access/internal/visits", report, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>
/// Takes visits from the requests and reports them to Access in the background, so counting never slows or fails a page or a sign-in.
/// A full queue drops the visit.
/// </summary>
public sealed class VisitRecorder : BackgroundService
{
    /// <summary>South Africa has no daylight saving time, so the fixed offset is exact.</summary>
    private static readonly TimeSpan SouthAfrica = TimeSpan.FromHours(2);

    private readonly Channel<SeenVisit> _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly IConnectionMultiplexer _redis;
    private readonly IGeoLookup _geo;
    private readonly VisitTrackingOptions _options;
    private readonly DemoEntryRateLimitOptions _clients;
    private readonly TimeProvider _time;
    private readonly ILogger<VisitRecorder> _logger;

    public VisitRecorder(
        IServiceScopeFactory scopes, IConnectionMultiplexer redis, IGeoLookup geo, IOptions<VisitTrackingOptions> options,
        IOptions<DemoEntryRateLimitOptions> clients, TimeProvider time, ILogger<VisitRecorder> logger)
    {
        (_scopes, _redis, _geo, _options, _clients, _time, _logger) = (scopes, redis, geo, options.Value, clients.Value, time, logger);
        _queue = Channel.CreateBounded<SeenVisit>(new BoundedChannelOptions(_options.QueueLength) { FullMode = BoundedChannelFullMode.DropWrite });
    }

    /// <summary>Counts the visitor behind this request, unless it is the owner's own browser (<see cref="OwnDevice"/>).</summary>
    public void Record(HttpContext http, string? referrer = null, string? landingPage = null, string? demoRole = null, bool automated = false)
    {
        if (!_options.Enabled || OwnDevice.Is(http.Request))
        {
            return;
        }

        _queue.Writer.TryWrite(new SeenVisit(
            http.Connection.RemoteIpAddress, http.Request.Headers.UserAgent.ToString(),
            VisitDetails.Referrer(referrer, http.Request.Host.Host), VisitDetails.LandingPage(landingPage), demoRole, automated));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var visit in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (await IdentifyAsync(visit) is not { } visitor)
                {
                    continue;
                }

                var report = Describe(visit, visitor);
                await using var scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IVisitsClient>().SendAsync(report, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning("A visit could not be recorded ({Reason})", exception.Message);
            }
        }
    }

    private VisitReport Describe(SeenVisit visit, string visitor)
    {
        var area = visit.Address is { } address ? _geo.Find(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address) : VisitorArea.Unknown;
        return new VisitReport(
            visitor, VisitDetails.Cut(area.Country), VisitDetails.Cut(area.City), VisitDetails.Cut(area.Network),
            visit.Referrer, VisitDetails.Device(visit.UserAgent), VisitDetails.Browser(visit.UserAgent), visit.LandingPage, visit.DemoRole,
            VisitDetails.IsLikelyBot(visit.UserAgent, area.Network, visit.Automated, _options));
    }

    /// <summary>
    /// The same value for the same address and browser during a calendar month (South African time), or null when the address already has
    /// <see cref="VisitTrackingOptions.MaxVisitorsPerAddress"/> browsers today. The random key lives only in Redis and expires after the
    /// month, so nobody, not even with the database, can work back to the address or follow a visitor from month to month. Redis keeps
    /// nothing over a restart: then there is a new key, and who comes back that month counts again.
    /// </summary>
    private async Task<string?> IdentifyAsync(SeenVisit visit)
    {
        var now = _time.GetUtcNow().ToOffset(SouthAfrica);
        var redis = _redis.GetDatabase();
        RedisKey name = _options.RedisKeyPrefix + "key:" + now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var monthEnd = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, SouthAfrica).AddMonths(1);
        await redis.StringSetAsync(name, RandomNumberGenerator.GetBytes(32), monthEnd - now + TimeSpan.FromHours(1), When.NotExists);
        var key = (byte[]?)await redis.StringGetAsync(name) ?? throw new InvalidOperationException("the month's key is gone");
        var client = DemoEntryRateLimit.ClientKey(visit.Address, _clients.Ipv6PrefixLength);
        var visitor = Hash(key, $"{client}|{visit.UserAgent}");

        // Today's browsers of this address, under a hash of the address. One reader works the queue, so check and add need no lock.
        RedisKey today = $"{_options.RedisKeyPrefix}client:{now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:{Hash(key, client)}";
        if (!await redis.SetContainsAsync(today, visitor))
        {
            if (await redis.SetLengthAsync(today) >= _options.MaxVisitorsPerAddress)
            {
                return null;
            }

            await redis.SetAddAsync(today, visitor);
            await redis.KeyExpireAsync(today, TimeSpan.FromDays(1));
        }

        return visitor;
    }

    private static string Hash(byte[] key, string text) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text)))[..32];
}

/// <summary>Marks the owner's own browsers once the owner has signed in there, so their later visits (also signed out) are not counted.</summary>
public static class OwnDevice
{
    public const string CookieName = "__Host-procure-own";

    public static bool Is(HttpRequest request) => request.Cookies.ContainsKey(CookieName);

    public static void Mark(HttpResponse response) => response.Cookies.Append(CookieName, "1", new CookieOptions
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true, MaxAge = TimeSpan.FromDays(365),
    });
}
