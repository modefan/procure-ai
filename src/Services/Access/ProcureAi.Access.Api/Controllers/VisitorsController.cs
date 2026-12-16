using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ProcureAi.Access.Application.Visitors;
using ProcureAi.BuildingBlocks.Web.Auth;

namespace ProcureAi.Access.Api.Controllers;

/// <summary>
/// Who visits the public site. Its own controller: the statistics belong to no tenant. The gateway reports visits; only the site's owner
/// (<see cref="SiteOwnerPolicy"/>) and the admin API key may read them, never a demo user, whatever their role.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/access")]
public sealed class VisitorsController(IVisitStore visits) : ControllerBase
{
    /// <summary>
    /// The visitors of a period (both days included, South African time; by default the last 30 days): how many, from where, which site
    /// they came from, which demo roles they tried, and the latest visits. Likely bots are counted apart.
    /// </summary>
    [HttpGet("visitors", Name = "GetVisitors")]
    [Authorize(Policy = SiteOwnerPolicy.Name)]
    [ProducesResponseType<VisitorReportDto>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<VisitorReportDto>> Get(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken)
    {
        if (from is { } first && to is { } last && (last < first || last.DayNumber - first.DayNumber >= VisitLimits.MaxReportDays))
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Invalid period",
                detail: $"'from' must not be after 'to', and a period covers at most {VisitLimits.MaxReportDays} days.");
        }

        if (from is null != to is null)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid period", detail: "Give both 'from' and 'to', or neither.");
        }

        Response.Headers.CacheControl = "no-store";
        return await visits.ReportAsync(from, to, cancellationToken);
    }

    /// <summary>Internal: the gateway reports a visit. Not idempotent on purpose: a repeated report only counts one page load more.</summary>
    [HttpPost("internal/visits", Name = "RecordVisit")]
    [Authorize(Policy = InternalPolicy.Name)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Record(RecordVisit visit, CancellationToken cancellationToken)
    {
        await visits.RecordAsync(visit, cancellationToken);
        return NoContent();
    }
}
