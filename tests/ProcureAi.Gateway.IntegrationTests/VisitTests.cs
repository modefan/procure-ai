using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ProcureAi.Gateway.Configuration;
using ProcureAi.Gateway.Visitors;

namespace ProcureAi.Gateway.IntegrationTests;

/// <summary>Counting visitors at the gateway: what reaches Access, and who is not counted.</summary>
[Collection(GatewayCollection.Name)]
public sealed class VisitTests(KeycloakFixture keycloak, RedisFixture redis)
{
    private const string Chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/158.0.0.0 Safari/537.36";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedGeo : IGeoLookup
    {
        public VisitorArea Find(IPAddress address) =>
            address.ToString() == "203.0.113.10" ? new VisitorArea("South Africa", "Cape Town", "Cool Ideas") : VisitorArea.Unknown;
    }

    private Task<GatewayHost> StartAsync(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["DemoLogin:Enabled"] = "true",
            ["DemoLogin:ClientSecret"] = keycloak.DemoLoginSecret,
            ["DemoLogin:Password"] = keycloak.DemoPassword,
        };
        foreach (var (key, value) in extra ?? [])
        {
            settings[key] = value;
        }

        return GatewayHost.StartAsync(keycloak, redis, settings, configureServices: services => services.AddSingleton<IGeoLookup, FixedGeo>());
    }

    private static HttpClient Browser(GatewayHost gateway, string userAgent = Chrome)
    {
        var browser = gateway.NewBrowser();
        browser.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        return browser;
    }

    private static Task<HttpResponseMessage> VisitAsync(HttpClient browser, object? body = null) =>
        browser.PostAsJsonAsync("/bff/visit", body ?? new { path = "/", referrer = "https://www.github.com/modefan?tab=1", automated = false }, Ct);

    private static async Task DemoLoginAsync(HttpClient browser, string user)
    {
        using var users = await browser.GetAsync("/bff/demo-login/users", Ct);
        var cookie = users.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal));
        using var login = new HttpRequestMessage(HttpMethod.Post, "/bff/demo-login") { Content = JsonContent.Create(new { user }) };
        login.Headers.Add("X-XSRF-TOKEN", Uri.UnescapeDataString(cookie["XSRF-TOKEN=".Length..].Split(';')[0]));
        (await browser.SendAsync(login, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private static async Task<IReadOnlyList<JsonElement>> ReportsAsync(GatewayHost gateway, int count)
    {
        for (var i = 0; i < 100 && gateway.Access.Visits.Count < count; i++)
        {
            await Task.Delay(100, Ct);
        }

        gateway.Access.Visits.Count.ShouldBe(count);
        return gateway.Access.Visits;
    }

    private static string? Text(JsonElement report, string name) => report.GetProperty(name).GetString();

    [Fact]
    public async Task A_visit_and_a_demo_login_reach_Access_as_one_visitor_without_the_address()
    {
        await using var gateway = await StartAsync();
        using var browser = Browser(gateway);

        (await VisitAsync(browser)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await DemoLoginAsync(browser, "tom");
        // Signed in, without an XSRF header (a beacon cannot send one).
        (await VisitAsync(browser)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var reports = await ReportsAsync(gateway, 3);
        var visit = reports[0];
        Text(visit, "country").ShouldBe("South Africa");
        Text(visit, "city").ShouldBe("Cape Town");
        Text(visit, "network").ShouldBe("Cool Ideas");
        Text(visit, "referrer").ShouldBe("github.com");
        Text(visit, "device").ShouldBe("Computer");
        Text(visit, "browser").ShouldBe("Chrome");
        Text(visit, "landingPage").ShouldBe("/");
        visit.GetProperty("likelyBot").GetBoolean().ShouldBeFalse();
        Text(reports[1], "demoRole").ShouldBe("tom");
        reports.Select(r => Text(r, "visitor")).Distinct().ShouldHaveSingleItem()!.ShouldMatch("^[0-9a-f]{32}$");
        reports.ShouldAllBe(r => !r.GetRawText().Contains("203.0.113.10"));
        var call = gateway.Access.Calls.First(c => c.Path.EndsWith("/internal/visits", StringComparison.Ordinal));
        call.HasBearer.ShouldBeTrue();
        call.CallingService.ShouldBe("gateway");
    }

    [Fact]
    public async Task Another_browser_and_another_month_are_another_visitor()
    {
        await using var gateway = await StartAsync();
        using var chrome = Browser(gateway);
        using var firefox = Browser(gateway, "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0");
        await VisitAsync(chrome);
        await VisitAsync(firefox);
        await ReportsAsync(gateway, 2);
        gateway.Clock.Advance(TimeSpan.FromDays(32));
        await VisitAsync(chrome);

        (await ReportsAsync(gateway, 3)).Select(r => Text(r, "visitor")).Distinct().Count().ShouldBe(3);
    }

    [Fact]
    public async Task One_address_counts_for_a_few_browsers_a_day_only()
    {
        await using var gateway = await StartAsync(new() { ["Visitors:MaxVisitorsPerAddress"] = "2" });
        using var first = Browser(gateway);
        await VisitAsync(first);
        for (var i = 0; i < 4; i++)
        {
            using var other = Browser(gateway, $"{Chrome} Variant/{i}");
            await VisitAsync(other);
        }

        await VisitAsync(first); // known today, so still reported

        (await ReportsAsync(gateway, 3)).Select(r => Text(r, "visitor")).Distinct().Count().ShouldBe(2);
        await Task.Delay(500, Ct);
        gateway.Access.Visits.Count.ShouldBe(3);
    }

    [Fact]
    public async Task The_owners_browser_is_not_counted_once_the_owner_signed_in()
    {
        await using var gateway = await StartAsync(new() { ["SiteOwner:UserId"] = ProcureAi.Contracts.DemoUsers.Tom });
        using var browser = Browser(gateway);
        await DemoLoginAsync(browser, "tom"); // counted: the browser is not known yet
        (await browser.GetFromJsonAsync<JsonElement>("/bff/user", Ct)).GetProperty("isSiteOwner").GetBoolean().ShouldBeTrue();

        await VisitAsync(browser);
        using var other = Browser(gateway);
        await VisitAsync(other);

        var reports = await ReportsAsync(gateway, 2);
        Text(reports[0], "demoRole").ShouldBe("tom");
        Text(reports[1], "landingPage").ShouldBe("/");
    }

    [Fact]
    public async Task A_demo_admin_is_not_the_site_owner()
    {
        await using var gateway = await StartAsync(new() { ["SiteOwner:UserId"] = "someone-else" });
        using var browser = Browser(gateway);
        await DemoLoginAsync(browser, "admin");
        (await browser.GetFromJsonAsync<JsonElement>("/bff/user", Ct)).GetProperty("isSiteOwner").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Anything_but_a_small_JSON_visit_is_refused()
    {
        await using var gateway = await StartAsync();
        using var browser = Browser(gateway);

        // What another site can send without a CORS preflight.
        (await browser.PostAsync("/bff/visit", new StringContent("{}", Encoding.UTF8, "text/plain"), Ct)).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await VisitAsync(browser, new { path = new string('x', 5000) })).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await browser.PostAsync("/bff/visit", new StringContent("{nonsense", Encoding.UTF8, "application/json"), Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await browser.PostAsync("/bff/visit", new StringContent("null", Encoding.UTF8, "application/json"), Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        gateway.Access.Visits.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Chrome, "Computer", "Chrome")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/158.0.0.0 Safari/537.36 Edg/158.0.0.0", "Computer", "Edge")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_7 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1", "Phone", "Safari")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; SM-X910) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/158.0.0.0 Safari/537.36", "Tablet", "Chrome")]
    public void Device_and_browser_come_from_the_user_agent(string userAgent, string device, string browser)
    {
        VisitDetails.Device(userAgent).ShouldBe(device);
        VisitDetails.Browser(userAgent).ShouldBe(browser);
    }

    [Theory]
    [InlineData("https://www.linkedin.com/feed?x=1", "linkedin.com")]
    [InlineData("https://daleabels.com/", "")]
    [InlineData("https://auth.daleabels.com/realms/x", "")]
    [InlineData("https://procure.daleabels.com/app", "")]
    [InlineData("https://notdaleabels.com/", "notdaleabels.com")]
    [InlineData("javascript:alert(1)", "")]
    [InlineData("http://xn--\u00e4.com/", "")]
    [InlineData("http://\uffff.com", "")]
    [InlineData(null, "")]
    public void Referrer_is_the_host_of_another_site(string? referrer, string expected) =>
        VisitDetails.Referrer(referrer, "procure.daleabels.com").ShouldBe(expected);

    [Theory]
    [InlineData(Chrome, "Cool Ideas Service Provider (Pty) Ltd", false, false)]
    [InlineData(Chrome, "Cool Ideas Service Provider (Pty) Ltd", true, true)]
    [InlineData(Chrome, "Hetzner Online GmbH", false, true)]
    [InlineData("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", "", false, true)]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 HeadlessChrome/149.0 Safari/537.36", "", false, true)]
    [InlineData("", "", false, true)]
    public async Task Bots_are_recognised_with_the_shipped_lists(string userAgent, string network, bool automated, bool expected)
    {
        await using var gateway = await StartAsync();
        var options = gateway.App.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<VisitTrackingOptions>>().Value;
        VisitDetails.IsLikelyBot(userAgent, network, automated, options).ShouldBe(expected);
    }
}
