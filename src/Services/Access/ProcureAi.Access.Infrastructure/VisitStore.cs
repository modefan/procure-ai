using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProcureAi.Access.Application.Visitors;

namespace ProcureAi.Access.Infrastructure;

/// <summary>
/// The visitor statistics in <c>site_visits</c>. One row per visitor and day, a cap on new rows per day and a retention period bound its
/// size: with the defaults (365 days, 500 people and 100 bots a day) never more than about 219 000 small rows (some 50 MB).
/// </summary>
public sealed class VisitStore(AccessDbContext db, TimeProvider time, IOptions<VisitorOptions> options) : IVisitStore
{
    private const int DefaultReportDays = 30;

    /// <summary>South Africa has no daylight saving time, so the fixed offset is exact.</summary>
    private static readonly TimeSpan SouthAfrica = TimeSpan.FromHours(2);

    private DateOnly Today => DateOnly.FromDateTime(time.GetUtcNow().ToOffset(SouthAfrica).DateTime);

    public async Task RecordAsync(RecordVisit visit, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var today = Today;
        var settings = options.Value;
        var cap = visit.LikelyBot ? settings.MaxBotsPerDay : settings.MaxPeoplePerDay;
        // A stored person can turn into a bot, which frees a place for a person: the total is what bounds the day.
        var total = settings.MaxPeoplePerDay + settings.MaxBotsPerDay;
        // A demo login follows the page load that was already counted.
        var loads = visit.DemoRole is null ? 1 : 0;
        string country = visit.Country ?? "", city = visit.City ?? "", network = visit.Network ?? "", referrer = visit.Referrer ?? "",
            device = visit.Device ?? "", browser = visit.Browser ?? "", landing = visit.LandingPage ?? "", role = visit.DemoRole ?? "";

        // One atomic statement. Plain SQL also bypasses the audit interceptor: a row per visit in audit_entries would defeat the bounds.
        // The cap is read without a lock: simultaneous first visits may pass it by a few rows.
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO site_visits AS v (day, visitor, first_seen, last_seen, page_loads, country, city, network, referrer, device, browser,
                                           landing_page, demo_roles, likely_bot)
             SELECT {today}, {visit.Visitor}, {now}, {now}, {loads}, {country}, {city}, {network}, {referrer}, {device}, {browser},
                    {landing}, {role}, {visit.LikelyBot}
             WHERE EXISTS (SELECT 1 FROM site_visits e WHERE e.day = {today} AND e.visitor = {visit.Visitor})
                OR (SELECT count(*) FROM site_visits c WHERE c.day = {today} AND c.likely_bot = {visit.LikelyBot}) < {cap}
                AND (SELECT count(*) FROM site_visits c WHERE c.day = {today}) < {total}
             ON CONFLICT (day, visitor) DO UPDATE SET
                 last_seen = excluded.last_seen,
                 page_loads = v.page_loads + excluded.page_loads,
                 country = coalesce(nullif(v.country, ''), excluded.country),
                 city = coalesce(nullif(v.city, ''), excluded.city),
                 network = coalesce(nullif(v.network, ''), excluded.network),
                 referrer = coalesce(nullif(v.referrer, ''), excluded.referrer),
                 landing_page = coalesce(nullif(v.landing_page, ''), excluded.landing_page),
                 demo_roles = CASE
                     WHEN excluded.demo_roles = '' OR excluded.demo_roles = ANY (string_to_array(v.demo_roles, ',')) THEN v.demo_roles
                     WHEN v.demo_roles = '' THEN excluded.demo_roles
                     WHEN length(v.demo_roles) + 1 + length(excluded.demo_roles) > {VisitLimits.Roles} THEN v.demo_roles
                     ELSE v.demo_roles || ',' || excluded.demo_roles END,
                 likely_bot = v.likely_bot OR excluded.likely_bot
             """,
            cancellationToken);

        // The primary key starts with the day, so this finds nothing quickly on all but the first visit of a day.
        var oldest = today.AddDays(-settings.RetentionDays);
        await db.SiteVisits.Where(v => v.Day < oldest).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<VisitorReportDto> ReportAsync(DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        var last = to ?? Today;
        var first = from ?? last.AddDays(1 - DefaultReportDays);
        var all = db.SiteVisits.AsNoTracking().Where(v => v.Day >= first && v.Day <= last);
        var people = all.Where(v => !v.LikelyBot);

        var perDay = await people.GroupBy(v => v.Day).Select(g => new { Day = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Day, g => g.Count, cancellationToken);
        var days = Enumerable.Range(0, last.DayNumber - first.DayNumber + 1)
            .Select(first.AddDays).Select(day => new VisitorDayDto(day, perDay.GetValueOrDefault(day))).ToList();

        var countries = await people.GroupBy(v => v.Country)
            .Select(g => new { Name = g.Key, Count = g.Select(v => v.Visitor).Distinct().Count() }).ToListAsync(cancellationToken);
        var cities = await people.GroupBy(v => new { v.City, v.Country })
            .Select(g => new { g.Key.City, g.Key.Country, Count = g.Select(v => v.Visitor).Distinct().Count() }).ToListAsync(cancellationToken);
        var referrers = await people.GroupBy(v => v.Referrer)
            .Select(g => new { Name = g.Key, Count = g.Select(v => v.Visitor).Distinct().Count() }).ToListAsync(cancellationToken);
        var demo = await people.Where(v => v.DemoRoles != "").Select(v => new { v.Visitor, v.DemoRoles }).ToListAsync(cancellationToken);
        var latest = await people.OrderByDescending(v => v.LastSeen).Take(VisitLimits.LatestVisits).ToListAsync(cancellationToken);

        return new VisitorReportDto(
            first, last,
            await people.Select(v => v.Visitor).Distinct().CountAsync(cancellationToken),
            demo.Select(d => d.Visitor).Distinct().Count(),
            await all.Where(v => v.LikelyBot).Select(v => v.Visitor).Distinct().CountAsync(cancellationToken),
            days,
            Ranked(countries.Select(c => (c.Name, c.Count))),
            Ranked(cities.Select(c => (c.City.Length == 0 ? c.Country : $"{c.City}, {c.Country}", c.Count))),
            Ranked(referrers.Select(r => (r.Name, r.Count))),
            Ranked(demo.SelectMany(d => Roles(d.DemoRoles).Select(role => (Role: role, d.Visitor))).Distinct()
                .GroupBy(d => d.Role).Select(g => (g.Key, g.Count()))),
            [.. latest.Select(v => new VisitDto(
                v.FirstSeen, v.LastSeen, v.PageLoads, v.Country, v.City, v.Network, v.Referrer, v.Device, v.Browser, v.LandingPage,
                Roles(v.DemoRoles)))]);
    }

    private static string[] Roles(string stored) => stored.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static List<VisitorCountDto> Ranked(IEnumerable<(string Name, int Count)> counts) =>
    [
        .. counts.OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal)
            .Take(VisitLimits.Names).Select(c => new VisitorCountDto(c.Name, c.Count)),
    ];
}
