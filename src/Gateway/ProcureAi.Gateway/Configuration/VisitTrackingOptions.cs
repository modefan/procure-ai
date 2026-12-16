using System.ComponentModel.DataAnnotations;

namespace ProcureAi.Gateway.Configuration;

/// <summary>The <c>Visitors</c> section: counting the visitors of the public site (plan 10).</summary>
public sealed class VisitTrackingOptions
{
    public const string SectionName = "Visitors";

    public bool Enabled { get; set; } = true;

    /// <summary>Redis key prefix of the monthly hash keys.</summary>
    [Required]
    public string RedisKeyPrefix { get; set; } = "procure:visits:";

    /// <summary>Reports waiting to be sent to Access; more are dropped (a flood must not use up memory).</summary>
    [Range(1, 10_000)]
    public int QueueLength { get; set; } = 200;

    /// <summary>
    /// How many different browsers of one address count per day. Without it one client that changes its user agent would fill the day's
    /// table and crowd out everyone else.
    /// </summary>
    [Range(1, 1000)]
    public int MaxVisitorsPerAddress { get; set; } = 20;

    /// <summary>A browser whose user agent holds one of these (any case) counts as a likely bot.</summary>
    public string[] BotUserAgents { get; set; } = [];

    /// <summary>So does a visitor from a network whose name holds one of these: hosting companies, not homes, phones or offices.</summary>
    public string[] HostingNetworks { get; set; } = [];

    [Required]
    public GeoOptions Geo { get; set; } = new();
}

/// <summary>
/// The free DB-IP Lite files (CC BY 4.0, so the visitors page names DB-IP). They are downloaded once a month and read here: no visitor's
/// address ever leaves our server.
/// </summary>
public sealed class GeoOptions
{
    /// <summary>Off: every visitor's area is unknown (local runs and tests).</summary>
    public bool Enabled { get; set; }

    /// <summary><c>{0}</c> is the month (<c>yyyy-MM</c>).</summary>
    [Required]
    public string CityUrl { get; set; } = "https://download.db-ip.com/free/dbip-city-lite-{0}.mmdb.gz";

    [Required]
    public string NetworkUrl { get; set; } = "https://download.db-ip.com/free/dbip-asn-lite-{0}.mmdb.gz";

    /// <summary>The largest file accepted after unpacking.</summary>
    [Range(1, 1024)]
    public int MaxFileMegabytes { get; set; } = 200;

    /// <summary>How long one download may take; a stalled one is tried again.</summary>
    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan DownloadTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How often it looks for a newer month, and how soon it tries again after a failure.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "7.00:00:00")]
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(12);

    [Range(typeof(TimeSpan), "00:00:10", "1.00:00:00")]
    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromMinutes(10);
}
