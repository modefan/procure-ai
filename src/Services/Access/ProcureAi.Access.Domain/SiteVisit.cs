namespace ProcureAi.Access.Domain;

/// <summary>
/// One visitor of the public site on one day (South African time): at most one row per visitor and day, however often they come back.
/// Not tenant data. Holds no address: <see cref="Visitor"/> is a keyed hash whose key the gateway forgets, so a row cannot be traced back
/// to an address. Written with one SQL upsert (<c>VisitStore</c>), never through the change tracker.
/// </summary>
public sealed class SiteVisit
{
    private SiteVisit()
    {
    }

    public DateOnly Day { get; private set; }

    /// <summary>The same visitor has the same value for a calendar month, then a new one.</summary>
    public string Visitor { get; private set; } = "";

    public DateTimeOffset FirstSeen { get; private set; }

    public DateTimeOffset LastSeen { get; private set; }

    public int PageLoads { get; private set; }

    /// <summary>Empty when unknown, like every text below.</summary>
    public string Country { get; private set; } = "";

    public string City { get; private set; } = "";

    /// <summary>The internet provider or company network.</summary>
    public string Network { get; private set; } = "";

    /// <summary>The host of the site the visitor came from.</summary>
    public string Referrer { get; private set; } = "";

    public string Device { get; private set; } = "";

    public string Browser { get; private set; } = "";

    /// <summary>The path of the first page opened.</summary>
    public string LandingPage { get; private set; } = "";

    /// <summary>The demo roles tried, comma separated (e.g. <c>tom,admin</c>).</summary>
    public string DemoRoles { get; private set; } = "";

    public bool LikelyBot { get; private set; }
}
