using System.ComponentModel.DataAnnotations;

namespace ProcureAi.Access.Application.Visitors;

/// <summary>The <c>Visitors</c> section: the bounds that keep the visitor table small.</summary>
public sealed class VisitorOptions
{
    public const string SectionName = "Visitors";

    /// <summary>Rows older than this are deleted when a visit is recorded.</summary>
    [Range(1, 3650)]
    public int RetentionDays { get; set; } = 365;

    /// <summary>New visitors stored per day; later ones that day are not stored.</summary>
    [Range(1, 100_000)]
    public int MaxPeoplePerDay { get; set; } = 500;

    /// <summary>The same for likely bots, counted apart so a wave of bots never crowds out people.</summary>
    [Range(1, 100_000)]
    public int MaxBotsPerDay { get; set; } = 100;
}

/// <summary>What the gateway reports about a visitor: the site was opened, or a demo role was tried (<see cref="DemoRole"/>).</summary>
public sealed record RecordVisit(
    [Required, RegularExpression("^[0-9a-f]{32}$")] string Visitor,
    [MaxLength(VisitLimits.Place)] string? Country,
    [MaxLength(VisitLimits.Place)] string? City,
    [MaxLength(VisitLimits.Place)] string? Network,
    [MaxLength(VisitLimits.Place)] string? Referrer,
    [MaxLength(VisitLimits.Short)] string? Device,
    [MaxLength(VisitLimits.Short)] string? Browser,
    [MaxLength(VisitLimits.Place)] string? LandingPage,
    [RegularExpression("^[a-z0-9-]{1,32}$")] string? DemoRole,
    bool LikelyBot);

public static class VisitLimits
{
    public const int Place = 100;
    public const int Short = 20;
    public const int Roles = 200;

    /// <summary>The longest period one report may cover.</summary>
    public const int MaxReportDays = 366;

    /// <summary>How many countries, cities and referrers a report lists at most (a referrer can be forged).</summary>
    public const int Names = 50;

    /// <summary>How many of the latest visits a report lists.</summary>
    public const int LatestVisits = 50;
}

/// <summary>
/// Who visited the site in a period. <see cref="Visitors"/> counts people: the same person on several days of a calendar month counts once
/// (a new month counts them again). <see cref="TriedDemo"/> of them signed in with a demo role. <see cref="LikelyBots"/> are left out of
/// every other number.
/// </summary>
public sealed record VisitorReportDto(
    DateOnly From, DateOnly To, int Visitors, int TriedDemo, int LikelyBots,
    IReadOnlyList<VisitorDayDto> Days,
    IReadOnlyList<VisitorCountDto> Countries,
    IReadOnlyList<VisitorCountDto> Cities,
    IReadOnlyList<VisitorCountDto> Referrers,
    IReadOnlyList<VisitorCountDto> DemoRoles,
    IReadOnlyList<VisitDto> Latest);

public sealed record VisitorDayDto(DateOnly Day, int Visitors);

/// <summary>A name (empty: unknown, or opened directly) and how many visitors it had.</summary>
public sealed record VisitorCountDto(string Name, int Visitors);

public sealed record VisitDto(
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen, int PageLoads, string Country, string City, string Network, string Referrer,
    string Device, string Browser, string LandingPage, IReadOnlyList<string> DemoRoles);

/// <summary>The visitor table. Not a Wolverine handler: recording is one statement that publishes nothing and needs no outbox.</summary>
public interface IVisitStore
{
    Task RecordAsync(RecordVisit visit, CancellationToken cancellationToken);

    /// <summary>Both days included; without them the last 30 days.</summary>
    Task<VisitorReportDto> ReportAsync(DateOnly? from, DateOnly? to, CancellationToken cancellationToken);
}
