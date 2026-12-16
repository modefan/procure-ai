using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using ProcureAi.Access.Application.Visitors;
using ProcureAi.Contracts;
using Shouldly;

namespace ProcureAi.Access.IntegrationTests;

/// <summary>The visitor statistics: what is stored, what bounds the table, and that only the owner and the admin key can read them.</summary>
[Collection(AccessInfraCollection.Name)]
public sealed class VisitorsTests(AccessInfraFixture infra)
{
    private const string ReportPath = "/api/v1/access/visitors";
    private const string RecordPath = "/api/v1/access/internal/visits";
    private const string Owner = "11111111-2222-3333-4444-555555555555";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_row_per_visitor_and_day_keeps_the_first_details_and_every_role()
    {
        var (factory, database) = await FactoryAsync();
        await using var _ = factory;
        using var client = factory.CreateClient();

        await RecordAsync(client, Visit('a') with { Referrer = "github.com", LandingPage = "/" });
        await RecordAsync(client, Visit('a') with { Referrer = "other.example", LandingPage = "/demos/procurement" });
        await RecordAsync(client, Visit('a') with { DemoRole = "tom" });
        await RecordAsync(client, Visit('a') with { DemoRole = "tom" });
        await RecordAsync(client, Visit('a') with { DemoRole = "admin" });
        await RecordAsync(client, Visit('b') with { Country = "India", City = "" });
        await RecordAsync(client, Visit('c') with { LikelyBot = true });

        (await ScalarAsync(database, "select count(*) from site_visits")).ShouldBe(3L);
        (await ScalarAsync(database, "select count(*) from audit_entries where table_name = 'site_visits'")).ShouldBe(0L, "visits are not audited");
        var report = await ReportAsync(client);
        (report.Visitors, report.TriedDemo, report.LikelyBots).ShouldBe((2, 1, 1));
        report.Days.Count.ShouldBe(30);
        report.Days[^1].Visitors.ShouldBe(2);
        report.Countries.ShouldBe([new("India", 1), new("South Africa", 1)]);
        report.Cities.ShouldBe([new("Cape Town, South Africa", 1), new("India", 1)]);
        report.Referrers.ShouldBe([new("", 1), new("github.com", 1)]);
        report.DemoRoles.ShouldBe([new("admin", 1), new("tom", 1)]);
        var first = report.Latest.Single(v => v.City == "Cape Town");
        first.PageLoads.ShouldBe(2, "a demo login is not a page load");
        first.LandingPage.ShouldBe("/");
        first.DemoRoles.ShouldBe(["tom", "admin"]);
    }

    [Fact]
    public async Task The_same_visitor_on_two_days_counts_once_in_the_total()
    {
        var (factory, database) = await FactoryAsync();
        await using var _ = factory;
        using var client = factory.CreateClient();
        await RecordAsync(client, Visit('a'));
        await ExecuteAsync(database, "update site_visits set day = day - 1");
        await RecordAsync(client, Visit('a'));

        var report = await ReportAsync(client);

        report.Visitors.ShouldBe(1);
        report.Days.TakeLast(2).Select(d => d.Visitors).ShouldBe([1, 1]);
    }

    [Fact]
    public async Task The_table_stays_bounded_by_the_daily_caps_and_the_retention()
    {
        var (factory, database) = await FactoryAsync(new()
        {
            ["Visitors:MaxPeoplePerDay"] = "2", ["Visitors:MaxBotsPerDay"] = "1", ["Visitors:RetentionDays"] = "10",
        });
        await using var _ = factory;
        using var client = factory.CreateClient();
        await RecordAsync(client, Visit('a'));
        await ExecuteAsync(database, "update site_visits set day = day - 11");
        await RecordAsync(client, Visit('b'));
        await ExecuteAsync(database, "insert into site_visits select day - 10, visitor, first_seen, last_seen, page_loads, country, city, network, referrer, device, browser, landing_page, demo_roles, likely_bot from site_visits");

        await RecordAsync(client, Visit('1') with { LikelyBot = true });
        await RecordAsync(client, Visit('2') with { LikelyBot = true });
        await RecordAsync(client, Visit('c'));
        await RecordAsync(client, Visit('d'));
        await RecordAsync(client, Visit('b') with { DemoRole = "tom" });

        (await ScalarAsync(database, "select string_agg(distinct left(visitor, 1), '' order by left(visitor, 1)) from site_visits")).ShouldBe("1bc");
        (await ScalarAsync(database, "select count(*) from site_visits")).ShouldBe(4L, "the row of 10 days ago is still within the retention, the one of 11 is gone");
        (await ScalarAsync(database, "select max(demo_roles) from site_visits")).ShouldBe("tom", "a known visitor is still updated when the day is full");
    }

    [Fact]
    public async Task Turning_people_into_bots_does_not_free_places()
    {
        var (factory, database) = await FactoryAsync(new() { ["Visitors:MaxPeoplePerDay"] = "2", ["Visitors:MaxBotsPerDay"] = "1" });
        await using var _ = factory;
        using var client = factory.CreateClient();

        foreach (var visitor in "abcdef")
        {
            await RecordAsync(client, Visit(visitor));
            await RecordAsync(client, Visit(visitor) with { LikelyBot = true });
        }

        (await ScalarAsync(database, "select count(*) from site_visits")).ShouldBe(3L);
    }

    [Fact]
    public async Task Only_the_owner_and_the_admin_key_may_read_and_only_services_may_write()
    {
        var (factory, _) = await FactoryAsync();
        await using var __ = factory;
        using var client = factory.CreateClient();

        (await SendAsync(client, HttpMethod.Get, ReportPath, TestAuth.CreateToken(Owner, "acme", "requester"))).ShouldBe(HttpStatusCode.OK);
        (await SendAsync(client, HttpMethod.Get, ReportPath, TestAuth.CreateToken(DemoUsers.Admin, "acme", "admin"))).ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(client, HttpMethod.Get, ReportPath, TestAuth.CreateServiceToken(AccessApiFactory.InternalClientId))).ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(client, HttpMethod.Get, ReportPath, null)).ShouldBe(HttpStatusCode.Unauthorized);

        (await SendAsync(client, HttpMethod.Post, RecordPath, TestAuth.CreateServiceToken(AccessApiFactory.InternalClientId))).ShouldBe(HttpStatusCode.NoContent);
        (await SendAsync(client, HttpMethod.Post, RecordPath, TestAuth.CreateToken(Owner, "acme", "admin"))).ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(client, HttpMethod.Post, RecordPath, null)).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Without_a_configured_owner_no_user_may_read()
    {
        var (factory, _) = await FactoryAsync(new() { ["SiteOwner:UserId"] = "" });
        await using var __ = factory;
        using var client = factory.CreateClient();

        (await SendAsync(client, HttpMethod.Get, ReportPath, TestAuth.CreateToken(Owner, "acme", "admin"))).ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("?from=2026-12-02&to=2026-12-01")]
    [InlineData("?from=2025-01-01&to=2026-12-01")]
    [InlineData("?from=2026-12-01")]
    [InlineData("?from=yesterday&to=today")]
    public async Task An_invalid_period_is_400(string query)
    {
        var (factory, _) = await FactoryAsync();
        await using var __ = factory;
        using var client = factory.CreateClient();
        (await client.SendAsync(WithKey(HttpMethod.Get, ReportPath + query), Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_demo_reset_keeps_the_visitors()
    {
        var (factory, database) = await FactoryAsync(new() { ["DemoReset:Enabled"] = "true" });
        await using var _ = factory;
        using var client = factory.CreateClient();
        await RecordAsync(client, Visit('a'));

        (await DemoResetProbe.ResetAsync(client, "access")).ShouldBe(HttpStatusCode.NoContent);

        (await ScalarAsync(database, "select count(*) from site_visits")).ShouldBe(1L);
    }

    private static RecordVisit Visit(char visitor) => new(
        new string(visitor, 32), "South Africa", "Cape Town", "Some Network", "", "Computer", "Chrome", "/", null, false);

    private async Task<(AccessApiFactory Factory, string Database)> FactoryAsync(Dictionary<string, string?>? settings = null)
    {
        var database = await infra.CreateSeededDatabaseAsync($"visits_{Guid.NewGuid():N}");
        var all = new Dictionary<string, string?> { ["SiteOwner:UserId"] = Owner, ["ConnectionStrings:accessdb"] = database };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        return (new AccessApiFactory(infra, settings: all), database);
    }

    private static HttpRequestMessage WithKey(HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, options: Json) };
        request.Headers.Add("X-Api-Key", TestAuth.ApiKey);
        return request;
    }

    private static async Task RecordAsync(HttpClient client, RecordVisit visit)
    {
        using var response = await client.SendAsync(WithKey(HttpMethod.Post, RecordPath, visit), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<VisitorReportDto> ReportAsync(HttpClient client)
    {
        using var response = await client.SendAsync(WithKey(HttpMethod.Get, ReportPath), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<VisitorReportDto>(Json, Ct))!;
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, HttpMethod method, string path, string? token)
    {
        using var request = new HttpRequestMessage(method, path) { Content = method == HttpMethod.Post ? JsonContent.Create(Visit('f'), options: Json) : null };
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        return (await client.SendAsync(request, Ct)).StatusCode;
    }

    private static async Task<object?> ScalarAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static Task ExecuteAsync(string database, string sql) => ScalarAsync(database, sql);
}
