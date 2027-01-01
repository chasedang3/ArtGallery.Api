using Microsoft.AspNetCore.Mvc;

namespace ArtGallery.Api.AuthorizationTests;

[ApiController]
[Route("__authorization-test/fallback")]
public sealed class FallbackPolicyTestController : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok(new { authenticated = User.Identity?.IsAuthenticated });
}
