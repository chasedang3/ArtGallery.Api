using ArtGallery.Api.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using System.IdentityModel.Tokens.Jwt;

namespace ArtGallery.Api.Authentication;

public static class CurrentAdminAuthorization
{
    public const string PolicyName = "CurrentAdmin";
}

public sealed class CurrentAdminRequirement : IAuthorizationRequirement
{
}

public sealed class CurrentAdminAuthorizationHandler : AuthorizationHandler<CurrentAdminRequirement>
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<CurrentAdminAuthorizationHandler> _logger;

    public CurrentAdminAuthorizationHandler(
        UserManager<ApplicationUser> userManager,
        ILogger<CurrentAdminAuthorizationHandler> logger)
    {
        _userManager = userManager;
        _logger = logger;
    }

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        CurrentAdminRequirement requirement)
    {
        var subjectClaims = context.User.FindAll(JwtRegisteredClaimNames.Sub).ToArray();
        if (subjectClaims.Length != 1 || !Guid.TryParseExact(subjectClaims[0].Value, "D", out var userId))
        {
            return;
        }

        try
        {
            var user = await _userManager.FindByIdAsync(userId.ToString("D"));
            if (user is not null && await _userManager.IsInRoleAsync(user, "Admin"))
            {
                context.Succeed(requirement);
            }
        }
        catch (Exception exception)
        {
            try
            {
                _logger.LogError(
                    "Current Admin membership validation failed ({ExceptionType}); access denied.",
                    exception.GetType().Name);
            }
            catch
            {
                // Logging providers must not change the fail-closed authorization outcome.
            }
        }
    }
}
