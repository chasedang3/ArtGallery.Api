using ArtGallery.Api.DTOs;

namespace ArtGallery.Api.Services.Interfaces;

public interface IAuthService
{
    Task<AuthLoginResult> LoginAsync(LoginRequestDto request);
}

public enum AuthLoginStatus
{
    Success,
    InvalidCredentials,
    Error
}

public sealed record AuthLoginResult(AuthLoginStatus Status, LoginResponseDto? Response = null);
