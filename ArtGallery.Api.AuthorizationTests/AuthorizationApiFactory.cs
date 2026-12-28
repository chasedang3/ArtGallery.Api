using ArtGallery.Api.Data;
using ArtGallery.Api.DTOs;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Services;
using ArtGallery.Api.Services.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class AuthorizationApiFactory : WebApplicationFactory<Program>
{
    private readonly byte[] _signingKey = RandomNumberGenerator.GetBytes(64);
    private readonly string _issuer = $"authorization-tests-{Guid.NewGuid():N}";
    private readonly string _audience = $"authorization-tests-client-{Guid.NewGuid():N}";
    private readonly string? _previousIssuer = Environment.GetEnvironmentVariable("Jwt__Issuer");
    private readonly string? _previousAudience = Environment.GetEnvironmentVariable("Jwt__Audience");
    private readonly string? _previousSigningKey = Environment.GetEnvironmentVariable("Jwt__SecretKey");
    private readonly string? _previousExpiration = Environment.GetEnvironmentVariable("Jwt__AccessTokenExpirationMinutes");

    public AuthorizationApiFactory()
    {
        Environment.SetEnvironmentVariable("Jwt__Issuer", _issuer);
        Environment.SetEnvironmentVariable("Jwt__Audience", _audience);
        Environment.SetEnvironmentVariable("Jwt__SecretKey", Convert.ToBase64String(_signingKey));
        Environment.SetEnvironmentVariable("Jwt__AccessTokenExpirationMinutes", "10");
    }

    public string Issuer => _issuer;

    public string Audience => _audience;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var testContentRoot = Path.Combine(AppContext.BaseDirectory, "TestContent");
        builder.UseContentRoot(testContentRoot);
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IArtworkService>();
            services.AddSingleton<IArtworkService, FakeArtworkService>();

            services.RemoveAll<ICategoryService>();
            services.AddSingleton<ICategoryService, FakeCategoryService>();

            services.RemoveAll<IAuthService>();
            services.AddSingleton<IAuthService, FakeAuthService>();

            services.RemoveAll<CloudinaryService>();
            var cloudinaryConfiguration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Cloudinary__CloudName"] = "authorization-test",
                    ["Cloudinary__ApiKey"] = "not-a-real-key",
                    ["Cloudinary__ApiSecret"] = "not-a-real-secret"
                })
                .Build();
            services.AddSingleton(new CloudinaryService(cloudinaryConfiguration));

            services.RemoveAll<AppDbContext>();
            services.RemoveAll<DbContextOptions<AppDbContext>>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Environment.SetEnvironmentVariable("Jwt__Issuer", _previousIssuer);
            Environment.SetEnvironmentVariable("Jwt__Audience", _previousAudience);
            Environment.SetEnvironmentVariable("Jwt__SecretKey", _previousSigningKey);
            Environment.SetEnvironmentVariable("Jwt__AccessTokenExpirationMinutes", _previousExpiration);
        }
    }

    public string CreateToken(
        string? role = null,
        string? issuer = null,
        string? audience = null,
        bool validSignature = true,
        bool expired = false)
    {
        var key = validSignature ? _signingKey : RandomNumberGenerator.GetBytes(64);
        var claims = role is null
            ? Array.Empty<Claim>()
            : [new Claim("role", role)];
        var now = DateTime.UtcNow;
        var notBefore = expired ? now.AddMinutes(-20) : now.AddSeconds(-5);
        var expires = expired ? now.AddMinutes(-10) : now.AddMinutes(5);
        var token = new JwtSecurityToken(
            issuer: issuer ?? _issuer,
            audience: audience ?? _audience,
            claims: claims,
            notBefore: notBefore,
            expires: expires,
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(key),
                SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

internal sealed class FakeArtworkService : IArtworkService
{
    public Task<List<ArtworkListDto>> GetPaginatedArtworks(
        int page, int pageSize, string? search, Guid? categoryId, ArtworkType? type) =>
        Task.FromResult(new List<ArtworkListDto>());

    public Task<int> CountArtworks(string? search, Guid? categoryId, ArtworkType? type) =>
        Task.FromResult(0);

    public Task<ArtworkDto?> GetArtworkById(Guid id) =>
        Task.FromResult<ArtworkDto?>(new ArtworkDto
        {
            Id = id,
            Title = "Authorization test artwork",
            ImageUrl = "https://test.invalid/artwork.jpg"
        });

    public Task<ArtworkCreateResult> CreateArtwork(ArtworkCreateUpdateDto dto) =>
        Task.FromResult(new ArtworkCreateResult
        {
            Success = true,
            ArtworkId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")
        });

    public Task<ArtworkUpdateResult> UpdateArtwork(Guid id, ArtworkCreateUpdateDto dto) =>
        Task.FromResult(ArtworkUpdateResult.Success);

    public Task<bool> DeleteArtwork(Guid id) => Task.FromResult(true);
}

internal sealed class FakeCategoryService : ICategoryService
{
    public Task<List<CategoryListDto>> GetAllCategories() =>
        Task.FromResult(new List<CategoryListDto>());

    public Task<CategoryCreateResult> CreateCategory(CategoryCreateDto? dto) =>
        Task.FromResult(new CategoryCreateResult
        {
            Status = CategoryCreateStatus.Success,
            Category = new Category
            {
                Id = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
                Name = dto?.Name ?? "Authorization test category",
                Slug = "authorization-test-category"
            }
        });

    public Task<CategoryDeleteResult> DeleteCategory(Guid id) =>
        Task.FromResult(CategoryDeleteResult.Success);
}

internal sealed class FakeAuthService : IAuthService
{
    public Task<AuthLoginResult> LoginAsync(LoginRequestDto request) =>
        Task.FromResult(new AuthLoginResult(AuthLoginStatus.InvalidCredentials));
}
