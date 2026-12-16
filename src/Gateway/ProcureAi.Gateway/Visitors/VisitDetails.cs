using ProcureAi.Gateway.Configuration;

namespace ProcureAi.Gateway.Visitors;

/// <summary>What a visitor's headers and page tell about them, cut to what is stored.</summary>
public static class VisitDetails
{
    private const int MaxLength = 100;

    /// <summary>Order matters: Edge and Opera also say Chrome, Chrome also says Safari.</summary>
    private static readonly (string Token, string Name)[] Browsers =
    [
        ("Edg", "Edge"), ("OPR/", "Opera"), ("SamsungBrowser/", "Samsung Internet"), ("Firefox/", "Firefox"), ("FxiOS/", "Firefox"),
        ("CriOS/", "Chrome"), ("Chrome/", "Chrome"), ("Safari/", "Safari"),
    ];

    public static string Browser(string userAgent) =>
        Browsers.FirstOrDefault(b => userAgent.Contains(b.Token, StringComparison.Ordinal)).Name ?? "Other";

    public static string Device(string userAgent) =>
        Has(userAgent, "iPad") || (Has(userAgent, "Android") && !Has(userAgent, "Mobile")) ? "Tablet"
        : Has(userAgent, "Mobi") ? "Phone"
        : "Computer";

    /// <summary>No user agent, one that names itself a bot, a browser driven by a script, or a hosting company's network.</summary>
    public static bool IsLikelyBot(string userAgent, string network, bool automated, VisitTrackingOptions options) =>
        automated
        || string.IsNullOrWhiteSpace(userAgent)
        || options.BotUserAgents.Any(bot => Has(userAgent, bot))
        || options.HostingNetworks.Any(host => Has(network, host));

    /// <summary>The host of another site, without <c>www.</c>; empty for none, this site itself, or anything that is not a web address.</summary>
    public static string Referrer(string? referrer, string ownHost)
    {
        if (!Uri.TryCreate(referrer, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || IsOwnSite(uri.Host, ownHost))
        {
            return "";
        }

        string host;
        try
        {
            host = uri.IdnHost.ToLowerInvariant();
        }
        catch (UriFormatException)
        {
            return ""; // a host TryCreate lets through but that is no valid name
        }

        return Cut(host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host);
    }

    /// <summary>Our own hosts share the domain under the app's host: the bare domain that redirects here, the sign-in page, the dashboard.</summary>
    private static bool IsOwnSite(string host, string ownHost)
    {
        var domain = ownHost.Count(c => c == '.') >= 2 ? ownHost[(ownHost.IndexOf('.') + 1)..] : ownHost;
        return host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The path only: a query string may hold personal data.</summary>
    public static string LandingPage(string? path) =>
        path is { Length: > 0 } && path[0] == '/' && !path.Any(char.IsControl) ? Cut(path.Split('?', '#')[0]) : "";

    public static string Cut(string text) => text.Length <= MaxLength ? text : text[..MaxLength];

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
}
