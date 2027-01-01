using ArtGallery.Api.Authentication;
using ArtGallery.Api.DTOs;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Services.Interfaces;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace ArtGallery.Api.Services;

public sealed class AuthService : IAuthService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly JwtSettings _jwtSettings;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        JwtSettings jwtSettings,
        ILogger<AuthService> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _jwtSettings = jwtSettings;
        _logger = logger;
    }

    public async Task<AuthLoginResult> LoginAsync(LoginRequestDto request)
    {
        try
        {
            var user = await _userManager.FindByEmailAsync(request.Email);
            if (user is null)
            {
                return new AuthLoginResult(AuthLoginStatus.InvalidCredentials);
            }

            var signInResult = await _signInManager.CheckPasswordSignInAsync(
                user,
                request.Password,
                lockoutOnFailure: true);
            if (!signInResult.Succeeded)
            {
                return new AuthLoginResult(AuthLoginStatus.InvalidCredentials);
            }

            var roles = await _userManager.GetRolesAsync(user);
            var issuedAtUtc = DateTime.UtcNow;
            var expiresAtUtc = issuedAtUtc.AddMinutes(_jwtSettings.AccessTokenExpirationMinutes);
            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, user.Id.ToString("D")),
                new(JwtRegisteredClaimNames.Email, user.Email!),
                new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
            };

            claims.AddRange(roles.Select(role => new Claim("role", role)));

            var token = new JwtSecurityToken(
                issuer: _jwtSettings.Issuer,
                audience: _jwtSettings.Audience,
                claims: claims,
                notBefore: issuedAtUtc,
                expires: expiresAtUtc,
                signingCredentials: new SigningCredentials(
                    _jwtSettings.CreateSigningKey(),
                    SecurityAlgorithms.HmacSha256));

            var accessToken = new JwtSecurityTokenHandler().WriteToken(token);

            return new AuthLoginResult(
                AuthLoginStatus.Success,
                new LoginResponseDto
                {
                    AccessToken = accessToken,
                    TokenType = "Bearer",
                    ExpiresAtUtc = expiresAtUtc,
                    User = new LoginUserDto
                    {
                        Id = user.Id,
                        Email = user.Email!,
                        Roles = roles.ToArray()
                    }
                });
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Authentication failed internally ({ExceptionType}).",
                exception.GetType().Name);
            return new AuthLoginResult(AuthLoginStatus.Error);
        }
    }
}
