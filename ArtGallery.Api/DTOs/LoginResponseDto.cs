namespace ArtGallery.Api.DTOs;

public sealed class LoginResponseDto
{
    public string AccessToken { get; init; } = string.Empty;

    public string TokenType { get; init; } = "Bearer";

    public DateTime ExpiresAtUtc { get; init; }

    public LoginUserDto User { get; init; } = new();
}

public sealed class LoginUserDto
{
    public Guid Id { get; init; }

    public string Email { get; init; } = string.Empty;

    public IReadOnlyList<string> Roles { get; init; } = [];
}
