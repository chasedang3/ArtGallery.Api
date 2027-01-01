using System.Net;
using System.Net.Http.Json;
using ArtGallery.Api.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class CurrentAdminAuthorizationTests
{
    [Fact]
    public async Task Removing_Admin_role_denies_the_same_previously_valid_token()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();
        var store = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var user = store.AddUser("revocation-test@example.invalid", "Test-only-Password-42!", "Admin");
        var token = factory.CreateToken(role: "Admin", subject: user.Id.ToString("D"));

        using (var beforeRevocation = await PostCategoryAsync(client, token))
        {
            Assert.Equal(HttpStatusCode.OK, beforeRevocation.StatusCode);
        }

        var userManager = factory.Services.GetRequiredService<UserManager<ApplicationUser>>();
        var removeResult = await userManager.RemoveFromRoleAsync(user, "Admin");
        Assert.True(removeResult.Succeeded);

        using var afterRevocation = await PostCategoryAsync(client, token);
        Assert.Equal(HttpStatusCode.Forbidden, afterRevocation.StatusCode);
    }

    [Fact]
    public async Task Deleted_user_cannot_use_an_existing_Admin_token()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();
        var store = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var user = store.AddUser("deletion-test@example.invalid", "Test-only-Password-42!", "Admin");
        var token = factory.CreateToken(role: "Admin", subject: user.Id.ToString("D"));

        var deleteResult = await factory.Services
            .GetRequiredService<UserManager<ApplicationUser>>()
            .DeleteAsync(user);
        Assert.True(deleteResult.Succeeded);

        using var response = await PostCategoryAsync(client, token);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Identity_lookup_failure_denies_Admin_access()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<InMemoryIdentityUserStore>().ThrowOnFindById = true;

        using var response = await PostCategoryAsync(
            client,
            factory.CreateToken(role: "Admin"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("not-a-guid", true)]
    public async Task Missing_or_invalid_subject_denies_Admin_access(string? subject, bool includeSubject)
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();

        using var response = await PostCategoryAsync(
            client,
            factory.CreateToken(role: "Admin", subject: subject, includeSubject: includeSubject));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static Task<HttpResponseMessage> PostCategoryAsync(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/categories")
        {
            Content = JsonContent.Create(new { name = "Current Admin policy test" })
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
