using System.Globalization;
using System.IO.Compression;
using System.Net;
using MaxMind.Db;
using Microsoft.Extensions.Options;
using ProcureAi.Gateway.Configuration;

namespace ProcureAi.Gateway.Visitors;

/// <summary>Where an address is, roughly. Empty texts when unknown.</summary>
public sealed record VisitorArea(string Country, string City, string Network)
{
    public static readonly VisitorArea Unknown = new("", "", "");
}

public interface IGeoLookup
{
    VisitorArea Find(IPAddress address);
}

/// <summary>
/// Looks addresses up in the DB-IP Lite files in the temp directory and keeps the files current. Until the first download is done, or
/// when it fails, every area is unknown; visits are counted all the same. The files are memory-mapped, so they cost page cache, not heap.
/// </summary>
public sealed class GeoDatabase(
    IHttpClientFactory clients, IOptions<VisitTrackingOptions> options, TimeProvider time, ILogger<GeoDatabase> logger)
    : BackgroundService, IGeoLookup
{
    public const string HttpClientName = "geo-database";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "procure-geo");
    private readonly Lock _lock = new();
    private Reader? _city;
    private Reader? _network;
    private string? _month;

    public VisitorArea Find(IPAddress address)
    {
        // The lock keeps a refresh from closing a file that is being read. Lookups take microseconds.
        lock (_lock)
        {
            var place = _city?.Find<Dictionary<string, object>>(address);
            var network = _network?.Find<Dictionary<string, object>>(address);
            return new VisitorArea(Name(place, "country"), Name(place, "city"), Text(network, "autonomous_system_organization"));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var geo = options.Value.Geo;
        if (!geo.Enabled)
        {
            return;
        }

        // A killed container leaves its files in /tmp, which outlives it.
        Clear();
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = geo.CheckInterval;
            try
            {
                await RefreshAsync(geo, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("The geo files could not be refreshed ({Reason}); trying again in {Wait}", exception.Message, geo.RetryInterval);
                wait = geo.RetryInterval;
            }

            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task RefreshAsync(GeoOptions geo, CancellationToken cancellationToken)
    {
        // A new month's file appears in its first days; until then last month's is used.
        var now = time.GetUtcNow();
        foreach (var month in new[] { Month(now), Month(now.AddMonths(-1)) })
        {
            if (month == _month)
            {
                return;
            }

            // The small file first: when it is not there yet, nothing large was downloaded for nothing.
            if (await DownloadAsync(geo.NetworkUrl, month, "network", geo, cancellationToken) is not { } network
                || await DownloadAsync(geo.CityUrl, month, "city", geo, cancellationToken) is not { } city)
            {
                continue;
            }

            var networkReader = new Reader(network);
            try
            {
                Use(new Reader(city), networkReader);
            }
            catch
            {
                networkReader.Dispose();
                throw;
            }

            _month = month;
            foreach (var old in Directory.EnumerateFiles(_directory).Where(f => f != city && f != network))
            {
                File.Delete(old);
            }

            logger.LogInformation("Visitor areas come from the DB-IP files of {Month}", month);
            return;
        }

        throw new InvalidOperationException("no file for this month or the last");
    }

    /// <returns>The unpacked file, or null when the month has none (404).</returns>
    private async Task<string?> DownloadAsync(string url, string month, string name, GeoOptions geo, CancellationToken stoppingToken)
    {
        // HttpClient.Timeout ends with the headers; this covers the whole file.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(geo.DownloadTimeout);
        var cancellationToken = timeout.Token;
        using var client = clients.CreateClient(HttpClientName);
        using var response = await client.GetAsync(
            string.Format(CultureInfo.InvariantCulture, url, month), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, $"{name}-{month}.mmdb");
        await using var packed = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var unpacked = new GZipStream(packed, CompressionMode.Decompress);
        await using var file = File.Create(path);
        var buffer = new byte[81920];
        int read;
        while ((read = await unpacked.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (file.Length + read > geo.MaxFileMegabytes * 1024L * 1024L)
            {
                throw new InvalidOperationException($"the {name} file is larger than {geo.MaxFileMegabytes} MB");
            }

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return path;
    }

    private void Use(Reader? city, Reader? network)
    {
        lock (_lock)
        {
            (_city, city) = (city, _city);
            (_network, network) = (network, _network);
        }

        city?.Dispose();
        network?.Dispose();
    }

    private static string Month(DateTimeOffset at) => at.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary><c>{ country: { names: { en: "South Africa" } } }</c></summary>
    private static string Name(Dictionary<string, object>? record, string key) =>
        record?.GetValueOrDefault(key) is Dictionary<string, object> part && part.GetValueOrDefault("names") is Dictionary<string, object> names
            ? Text(names, "en")
            : "";

    private static string Text(Dictionary<string, object>? record, string key) => record?.GetValueOrDefault(key) as string ?? "";

    public override void Dispose()
    {
        Use(null, null);
        if (_month is not null)
        {
            Clear();
        }

        base.Dispose();
    }

    private void Clear()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // In use or gone: the next start clears it.
        }
    }
}
