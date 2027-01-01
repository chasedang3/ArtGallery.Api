using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ArtGallery.Api.DTOs;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class LoginSecurityTests
{
    private const string Email = "admin-login-test@example.invalid";
    private const string Password = "Test-only-Password-42!";

    [Fact]
    public async Task Correct_password_returns_the_existing_contract_and_valid_admin_jwt()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<InMemoryIdentityUserStore>().AddUser(Email, Password, "Admin");

        using var response = await PostLoginAsync(client, Email, Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<LoginResponseDto>(
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body.AccessToken));
        Assert.Equal("Bearer", body.TokenType);
        Assert.Equal(Email, body.User.Email);
        Assert.Contains("Admin", body.User.Roles);

        var token = new JwtSecurityTokenHandler().ReadJwtToken(body.AccessToken);
        Assert.Equal(factory.Issuer, token.Issuer);
        Assert.Contains(factory.Audience, token.Audiences);
        Assert.Contains(token.Claims, claim => claim.Type == "sub");
        Assert.Contains(token.Claims, claim => claim.Type == "email" && claim.Value == Email);
        Assert.Contains(token.Claims, claim => claim.Type == "jti");
        Assert.Contains(token.Claims, claim => claim.Type == "role" && claim.Value == "Admin");
        Assert.InRange(token.ValidTo, DateTime.UtcNow.AddMinutes(8), DateTime.UtcNow.AddMinutes(11));

        using var protectedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/artworks")
        {
            Content = JsonContent.Create(new
            {
                title = "Login test",
                description = "Test payload",
                price = 1,
                imageUrl = "https://test.invalid/image.jpg",
                type = "Canvas",
                isAvailable = true,
                categoryIds = Array.Empty<Guid>()
            })
        };
        protectedRequest.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", body.AccessToken);

        using var protectedResponse = await client.SendAsync(
            protectedRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, protectedResponse.StatusCode);
    }

    [Fact]
    public async Task Incorrect_password_increments_identity_failed_access_count()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var user = userStore.AddUser(Email, Password);

        using var response = await PostLoginAsync(client, Email, "wrong-password");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, userStore.FindByEmail(Email)!.AccessFailedCount);
        Assert.Equal(Email, user.Email);
    }

    [Fact]
    public async Task Fifth_incorrect_password_locks_user_and_locked_response_matches_invalid_credentials()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        userStore.AddUser(Email, Password);

        string? invalidCredentialsBody = null;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var response = await PostLoginAsync(client, Email, "wrong-password");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            invalidCredentialsBody = await response.Content.ReadAsStringAsync(
                TestContext.Current.CancellationToken);
        }

        var user = userStore.FindByEmail(Email)!;
        Assert.True(user.LockoutEnd > DateTimeOffset.UtcNow);

        using var lockedResponse = await PostLoginAsync(client, Email, Password);
        Assert.Equal(HttpStatusCode.Unauthorized, lockedResponse.StatusCode);
        Assert.Equal(
            invalidCredentialsBody,
            await lockedResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Successful_login_resets_failed_access_count()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var user = userStore.AddUser(Email, Password);

        using (var firstFailure = await PostLoginAsync(client, Email, "wrong-password"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, firstFailure.StatusCode);
        }

        using (var secondFailure = await PostLoginAsync(client, Email, "wrong-password"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, secondFailure.StatusCode);
        }

        Assert.Equal(2, user.AccessFailedCount);

        using var success = await PostLoginAsync(client, Email, Password);

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.Equal(0, user.AccessFailedCount);
        Assert.Null(user.LockoutEnd);
    }

    [Fact]
    public async Task Unknown_email_and_wrong_password_have_the_same_generic_response()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<InMemoryIdentityUserStore>().AddUser(Email, Password);

        using var wrongPassword = await PostLoginAsync(client, Email, "wrong-password");
        using var unknownEmail = await PostLoginAsync(client, "missing@example.invalid", Password);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal(
            await wrongPassword.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            await unknownEmail.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rate_limit_rejects_the_eleventh_login_and_does_not_limit_other_routes()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();

        for (var requestNumber = 1; requestNumber <= 10; requestNumber++)
        {
            using var response = await PostLoginAsync(client, "missing@example.invalid", Password);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var limitedResponse = await PostLoginAsync(client, "missing@example.invalid", Password);
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedResponse.StatusCode);
        Assert.True(limitedResponse.Headers.TryGetValues("Retry-After", out var retryAfterValues));
        Assert.True(int.TryParse(retryAfterValues!.Single(), out var retryAfterSeconds));
        Assert.InRange(retryAfterSeconds, 1, 60);

        using var artworkResponse = await client.GetAsync(
            "/api/artworks",
            TestContext.Current.CancellationToken);
        using var categoryResponse = await client.GetAsync(
            "/api/categories",
            TestContext.Current.CancellationToken);
        using var protectedResponse = await client.PostAsJsonAsync(
            "/api/categories",
            new { name = "Authorization test" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, artworkResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, categoryResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, protectedResponse.StatusCode);
    }

    private static Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequestDto { Email = email, Password = password },
            TestContext.Current.CancellationToken);
}
