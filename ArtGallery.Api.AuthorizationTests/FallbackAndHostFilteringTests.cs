using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class FallbackAndHostFilteringTests
{
    [Fact]
    public async Task Fallback_policy_requires_authentication_for_endpoints_without_auth_metadata()
    {
        using var factory = new AuthorizationApiFactory();
        using var client = factory.CreateClient();

        using var anonymousResponse = await client.GetAsync(
            "/__authorization-test/fallback",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        using var authenticatedRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/__authorization-test/fallback");
        authenticatedRequest.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            factory.CreateToken(role: "Customer"));
        using var authenticatedResponse = await client.SendAsync(
            authenticatedRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, authenticatedResponse.StatusCode);
    }

    [Fact]
    public async Task Test_host_filter_accepts_only_the_configured_test_hostname()
    {
        using var factory = new AuthorizationApiFactory("allowed.example.invalid");
        using var client = factory.CreateClient();

        using var allowedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/artworks");
        allowedRequest.Headers.Host = "allowed.example.invalid";
        using var allowedResponse = await client.SendAsync(
            allowedRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);

        using var deniedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/artworks");
        deniedRequest.Headers.Host = "not-allowed.example.invalid";
        using var deniedResponse = await client.SendAsync(
            deniedRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, deniedResponse.StatusCode);
    }
}
