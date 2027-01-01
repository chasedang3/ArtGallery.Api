using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ArtGallery.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class AuthorizationTests : IClassFixture<AuthorizationApiFactory>
{
    private readonly AuthorizationApiFactory _factory;

    public AuthorizationTests(AuthorizationApiFactory factory)
    {
        _factory = factory;
    }

    public static IEnumerable<object[]> PublicEndpointCases =>
    [
        ["GET", "/api/artworks", HttpStatusCode.OK],
        ["GET", "/api/artworks/cccccccc-cccc-cccc-cccc-cccccccccccc", HttpStatusCode.OK],
        ["GET", "/api/categories", HttpStatusCode.OK],
        ["POST", "/api/auth/login", HttpStatusCode.Unauthorized]
    ];

    public static IEnumerable<object[]> ProtectedEndpointCases =>
    [
        ["POST", "/api/artworks"],
        ["PUT", "/api/artworks/cccccccc-cccc-cccc-cccc-cccccccccccc"],
        ["DELETE", "/api/artworks/cccccccc-cccc-cccc-cccc-cccccccccccc"],
        ["POST", "/api/categories"],
        ["DELETE", "/api/categories/cccccccc-cccc-cccc-cccc-cccccccccccc"],
        ["POST", "/api/upload"]
    ];

    public static IEnumerable<object[]> ProtectedAuthenticationCases
    {
        get
        {
            foreach (var endpoint in ProtectedEndpointCases)
            {
                var method = (string)endpoint[0];
                var path = (string)endpoint[1];
                yield return [method, path, "none", (int)HttpStatusCode.Unauthorized];
                yield return [method, path, "malformed", (int)HttpStatusCode.Unauthorized];
                yield return [method, path, "invalid-signature", (int)HttpStatusCode.Unauthorized];
                yield return [method, path, "expired", (int)HttpStatusCode.Unauthorized];
                yield return [method, path, "wrong-issuer", (int)HttpStatusCode.Unauthorized];
                yield return [method, path, "wrong-audience", (int)HttpStatusCode.Unauthorized];
                yield return [method, path, "admin-without-role-claim", (int)ExpectedAuthorizedStatus(path)];
                yield return [method, path, "customer", (int)HttpStatusCode.Forbidden];
                yield return [method, path, "forged-admin", (int)HttpStatusCode.Forbidden];
                yield return [method, path, "missing-subject", (int)HttpStatusCode.Forbidden];
                yield return [method, path, "invalid-subject", (int)HttpStatusCode.Forbidden];
                yield return [method, path, "admin", (int)ExpectedAuthorizedStatus(path)];
            }
        }
    }

    [Fact]
    public void Host_uses_test_content_root_and_has_no_database_context_registration()
    {
        var environment = _factory.Services.GetRequiredService<IWebHostEnvironment>();
        var expectedContentRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "TestContent"));

        Assert.Equal(expectedContentRoot, Path.GetFullPath(environment.ContentRootPath));
        Assert.Equal("Testing", environment.EnvironmentName);
        Assert.Null(_factory.Services.GetService<AppDbContext>());
    }

    [Theory]
    [MemberData(nameof(PublicEndpointCases))]
    public async Task Public_endpoints_are_reachable_without_a_token(
        string method,
        string path,
        HttpStatusCode expectedStatus)
    {
        using var client = _factory.CreateClient();
        using var request = CreateRequest(method, path);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, response.StatusCode);
        if (path == "/api/auth/login")
        {
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("Invalid email or password", body);
        }
    }

    [Theory]
    [MemberData(nameof(ProtectedAuthenticationCases))]
    public async Task Protected_endpoints_enforce_the_real_jwt_and_admin_role_policy(
        string method,
        string path,
        string authenticationCase,
        int expectedStatus)
    {
        using var client = _factory.CreateClient();
        using var request = CreateRequest(method, path);

        if (authenticationCase != "none")
        {
            var token = authenticationCase switch
            {
                "malformed" => "not-a-jwt",
                "invalid-signature" => _factory.CreateToken(role: "Admin", validSignature: false),
                "expired" => _factory.CreateToken(role: "Admin", expired: true),
                "wrong-issuer" => _factory.CreateToken(role: "Admin", issuer: "wrong-issuer"),
                "wrong-audience" => _factory.CreateToken(role: "Admin", audience: "wrong-audience"),
                "admin-without-role-claim" => _factory.CreateToken(subject: AuthorizationApiFactory.AdminUserId.ToString("D")),
                "customer" => _factory.CreateToken(role: "Customer"),
                "forged-admin" => _factory.CreateToken(role: "Admin", subject: AuthorizationApiFactory.CustomerUserId.ToString("D")),
                "missing-subject" => _factory.CreateToken(role: "Admin", includeSubject: false),
                "invalid-subject" => _factory.CreateToken(role: "Admin", subject: "not-a-guid"),
                "admin" => _factory.CreateToken(role: "Admin"),
                _ => throw new InvalidOperationException($"Unknown test case: {authenticationCase}")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal((HttpStatusCode)expectedStatus, response.StatusCode);
    }

    private static HttpStatusCode ExpectedAuthorizedStatus(string path) => path switch
    {
        "/api/artworks" => HttpStatusCode.Created,
        "/api/categories" => HttpStatusCode.OK,
        "/api/upload" => HttpStatusCode.BadRequest,
        _ when path.StartsWith("/api/artworks/", StringComparison.Ordinal) &&
               path.Contains("/", StringComparison.Ordinal) => HttpStatusCode.NoContent,
        _ when path.StartsWith("/api/categories/", StringComparison.Ordinal) => HttpStatusCode.NoContent,
        _ => throw new InvalidOperationException($"No expected status configured for {path}")
    };

    private static HttpRequestMessage CreateRequest(string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        switch (path)
        {
            case "/api/artworks":
                request.Content = JsonContent.Create(new
                {
                    title = "Authorization test",
                    description = "Test payload",
                    price = 1,
                    imageUrl = "https://test.invalid/artwork.jpg",
                    type = "Canvas",
                    isAvailable = true,
                    categoryIds = Array.Empty<Guid>()
                });
                break;
            case "/api/categories":
                request.Content = JsonContent.Create(new { name = "Authorization test" });
                break;
            case "/api/auth/login":
                request.Content = JsonContent.Create(new
                {
                    email = "authorization-test@example.invalid",
                    password = "not-a-real-password"
                });
                break;
            case "/api/upload":
                request.Content = new MultipartFormDataContent();
                break;
            default:
                if (method == "PUT")
                {
                    request.Content = JsonContent.Create(new
                    {
                        title = "Authorization test",
                        description = "Test payload",
                        price = 1,
                        imageUrl = "https://test.invalid/artwork.jpg",
                        type = "Canvas",
                        isAvailable = true,
                        categoryIds = Array.Empty<Guid>()
                    });
                }
                break;
        }

        return request;
    }
}
