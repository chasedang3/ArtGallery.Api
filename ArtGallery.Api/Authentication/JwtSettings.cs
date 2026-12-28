using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;

namespace ArtGallery.Api.Authentication;

public sealed class JwtSettings
{
    public const string SectionName = "Jwt";
    public const int DefaultAccessTokenExpirationMinutes = 30;

    private readonly byte[] _signingKey;

    private JwtSettings(
        string issuer,
        string audience,
        byte[] signingKey,
        int accessTokenExpirationMinutes)
    {
        Issuer = issuer;
        Audience = audience;
        _signingKey = signingKey;
        AccessTokenExpirationMinutes = accessTokenExpirationMinutes;
    }

    public string Issuer { get; }

    public string Audience { get; }

    public int AccessTokenExpirationMinutes { get; }

    public static JwtSettings FromConfiguration(IConfiguration configuration)
    {
        var issuer = configuration[$"{SectionName}:Issuer"]?.Trim();
        var audience = configuration[$"{SectionName}:Audience"]?.Trim();
        var secretKey = configuration[$"{SectionName}:SecretKey"];
        var expirationValue = configuration[$"{SectionName}:AccessTokenExpirationMinutes"];

        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(audience))
        {
            throw InvalidConfiguration();
        }

        var expirationMinutes = DefaultAccessTokenExpirationMinutes;
        if (!string.IsNullOrWhiteSpace(expirationValue) &&
            (!int.TryParse(expirationValue, out expirationMinutes) || expirationMinutes is < 1 or > 1440))
        {
            throw InvalidConfiguration();
        }

        byte[] signingKey;
        try
        {
            signingKey = Convert.FromBase64String(secretKey ?? string.Empty);
        }
        catch (FormatException)
        {
            throw InvalidConfiguration();
        }

        if (signingKey.Length < 32)
        {
            throw InvalidConfiguration();
        }

        return new JwtSettings(issuer, audience, signingKey, expirationMinutes);
    }

    public TokenValidationParameters CreateTokenValidationParameters() => new()
    {
        ValidateIssuer = true,
        ValidIssuer = Issuer,
        ValidateAudience = true,
        ValidAudience = Audience,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(_signingKey),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        NameClaimType = JwtRegisteredClaimNames.Sub,
        RoleClaimType = "role",
        ClockSkew = TimeSpan.FromSeconds(30)
    };

    public SymmetricSecurityKey CreateSigningKey() => new(_signingKey);

    private static InvalidOperationException InvalidConfiguration() => new(
        "JWT configuration is invalid. Configure Jwt:Issuer, Jwt:Audience, " +
        "Jwt:SecretKey as Base64-encoded random key material of at least 32 bytes, " +
        "and Jwt:AccessTokenExpirationMinutes between 1 and 1440.");
}
