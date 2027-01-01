using ArtGallery.Api.DTOs;
using ArtGallery.Api.Services.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;

namespace ArtGallery.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly IAuthService _authService;

    public AuthController(IAuthService authService)
    {
        _authService = authService;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("LoginPerClient")]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Login([FromBody] LoginRequestDto request)
    {
        var result = await _authService.LoginAsync(request);

        return result.Status switch
        {
            AuthLoginStatus.Success => Ok(result.Response),
            AuthLoginStatus.InvalidCredentials => Unauthorized(new
            {
                message = "Invalid email or password."
            }),
            AuthLoginStatus.Error => StatusCode(StatusCodes.Status500InternalServerError, new
            {
                message = "Authentication could not be completed."
            }),
            _ => throw new InvalidOperationException($"Unexpected login result: {result.Status}")
        };
    }
}
