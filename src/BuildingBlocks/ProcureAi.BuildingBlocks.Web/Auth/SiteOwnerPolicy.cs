using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace ProcureAi.BuildingBlocks.Web.Auth;

/// <summary>
/// Policy for what only the owner of this site may see (the visitor statistics): the one user of <see cref="SiteOwnerOptions"/>, or the
/// admin API key. Not a permission of the matrix on purpose: anyone can sign in as the demo admin and edit the matrix, so a permission
/// would be open to every visitor.
/// </summary>
public static class SiteOwnerPolicy
{
    public const string Name = "site-owner";
}

/// <summary>The <c>SiteOwner</c> section.</summary>
public sealed class SiteOwnerOptions
{
    public const string SectionName = "SiteOwner";

    /// <summary>The owner's user ID (the token's <c>sub</c>). Empty: nobody but the admin API key.</summary>
    [MaxLength(64)]
    public string UserId { get; set; } = "";

    public bool IsOwner(string? userId) => UserId.Length > 0 && string.Equals(UserId, userId, StringComparison.Ordinal);
}

internal sealed class SiteOwnerRequirement : IAuthorizationRequirement;

internal sealed class SiteOwnerAuthorizationHandler(ICurrentUser user, IOptions<SiteOwnerOptions> options)
    : AuthorizationHandler<SiteOwnerRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, SiteOwnerRequirement requirement)
    {
        if (user.IsAdminApiKey || (!user.IsServiceAccount && options.Value.IsOwner(user.UserId)))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
