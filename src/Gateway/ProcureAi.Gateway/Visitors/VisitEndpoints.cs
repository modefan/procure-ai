using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProcureAi.BuildingBlocks.Web.Access;
using ProcureAi.BuildingBlocks.Web.Http;
using ProcureAi.BuildingBlocks.Web.Options;
using ProcureAi.Gateway.Bff;
using ProcureAi.Gateway.Configuration;

namespace ProcureAi.Gateway.Visitors;

/// <summary>
/// <c>POST /bff/visit</c>: the web app reports that a person is using the page (sent once per page load, at the first tap, wheel turn, key or
/// mouse movement, which most bots never make). Anonymous and XSRF-exempt, because <c>sendBeacon</c> cannot set headers; a JSON body is
/// required, which another site cannot send here without a CORS preflight. Answers 204 whatever happens to the visit.
/// </summary>
public static class VisitEndpoints
{
    public const string Path = "/bff/visit";

    private const int MaxBodyBytes = 4096;

    private sealed record Body(string? Path, string? Referrer, bool Automated);

    public static bool IsVisitPath(PathString path) =>
        path.HasValue && path.Value!.TrimEnd('/').Equals(Path, StringComparison.OrdinalIgnoreCase);

    public static IServiceCollection AddVisitTracking(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddValidatedOptions<VisitTrackingOptions>(configuration, VisitTrackingOptions.SectionName);
        services.AddHttpClient(GeoDatabase.HttpClientName);
        services.AddSingleton<GeoDatabase>();
        services.TryAddSingleton<IGeoLookup>(sp => sp.GetRequiredService<GeoDatabase>());
        services.AddHostedService(sp => sp.GetRequiredService<GeoDatabase>());
        services.AddSingleton<VisitRecorder>();
        services.AddHostedService(sp => sp.GetRequiredService<VisitRecorder>());
        services.AddProcureAiServiceClient<IVisitsClient, VisitsClient>(AccessClientSetup.AccessServiceName);
        return services;
    }

    public static IEndpointRouteBuilder MapVisits(this IEndpointRouteBuilder app)
    {
        app.MapPost(Path, AcceptAsync).AllowAnonymous().RequireRateLimiting(DemoEntryRateLimit.PolicyName);
        return app;
    }

    private static async Task<IResult> AcceptAsync(HttpContext http, VisitRecorder visits)
    {
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        // One byte more than allowed, so a body that declares no length is bounded too.
        var buffer = new byte[MaxBodyBytes + 1];
        var length = await http.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, http.RequestAborted);
        if (length > MaxBodyBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        Body? body;
        try
        {
            body = JsonSerializer.Deserialize<Body>(buffer.AsSpan(0, length), JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            body = null;
        }

        if (body is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Not a visit");
        }

        visits.Record(http, body.Referrer, body.Path, automated: body.Automated);
        return Results.NoContent();
    }
}
