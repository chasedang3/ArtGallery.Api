using ArtGallery.Api.Services;
using CloudinaryDotNet;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class CloudinaryConfigurationTests
{
    [Fact]
    public void Constructor_uses_hierarchical_configuration_values()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cloudinary:CloudName"] = "hierarchical-test-cloud",
                ["Cloudinary:ApiKey"] = "hierarchical-test-key",
                ["Cloudinary:ApiSecret"] = "hierarchical-test-secret"
            })
            .Build();

        var account = GetAccount(new CloudinaryService(configuration));

        Assert.Equal("hierarchical-test-cloud", account.Cloud);
        Assert.Equal("hierarchical-test-key", account.ApiKey);
        Assert.Equal("hierarchical-test-secret", account.ApiSecret);
    }

    [Fact]
    public void Environment_double_underscore_keys_are_resolved_as_hierarchical_configuration()
    {
        const string cloudNameVariable = "Cloudinary__CloudName";
        const string apiKeyVariable = "Cloudinary__ApiKey";
        const string apiSecretVariable = "Cloudinary__ApiSecret";
        var previousCloudName = Environment.GetEnvironmentVariable(cloudNameVariable);
        var previousApiKey = Environment.GetEnvironmentVariable(apiKeyVariable);
        var previousApiSecret = Environment.GetEnvironmentVariable(apiSecretVariable);

        try
        {
            Environment.SetEnvironmentVariable(cloudNameVariable, "environment-test-cloud");
            Environment.SetEnvironmentVariable(apiKeyVariable, "environment-test-key");
            Environment.SetEnvironmentVariable(apiSecretVariable, "environment-test-secret");

            var configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables()
                .Build();

            var account = GetAccount(new CloudinaryService(configuration));

            Assert.Equal("environment-test-cloud", account.Cloud);
            Assert.Equal("environment-test-key", account.ApiKey);
            Assert.Equal("environment-test-secret", account.ApiSecret);
        }
        finally
        {
            Environment.SetEnvironmentVariable(cloudNameVariable, previousCloudName);
            Environment.SetEnvironmentVariable(apiKeyVariable, previousApiKey);
            Environment.SetEnvironmentVariable(apiSecretVariable, previousApiSecret);
        }
    }

    [Theory]
    [InlineData("Cloudinary:CloudName", null)]
    [InlineData("Cloudinary:CloudName", " ")]
    [InlineData("Cloudinary:ApiKey", null)]
    [InlineData("Cloudinary:ApiKey", " ")]
    [InlineData("Cloudinary:ApiSecret", null)]
    [InlineData("Cloudinary:ApiSecret", " ")]
    public void Constructor_rejects_missing_or_blank_settings_without_exposing_values(
        string missingSetting,
        string? missingValue)
    {
        const string secretSentinel = "test-secret-value-must-not-appear-in-error";
        var values = new Dictionary<string, string?>
        {
            ["Cloudinary:CloudName"] = "test-cloud",
            ["Cloudinary:ApiKey"] = secretSentinel,
            ["Cloudinary:ApiSecret"] = secretSentinel
        };
        values[missingSetting] = missingValue;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var error = Assert.Throws<InvalidOperationException>(() => new CloudinaryService(configuration));

        Assert.Contains(missingSetting, error.Message);
        Assert.DoesNotContain(secretSentinel, error.Message);
    }

    [Fact]
    public void Authorization_factory_resolves_cloudinary_service_without_external_access()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);

        var service = factory.Services.GetRequiredService<CloudinaryService>();

        Assert.NotNull(service);
    }

    private static Account GetAccount(CloudinaryService service)
    {
        var field = typeof(CloudinaryService).GetField("_cloudinary", BindingFlags.Instance | BindingFlags.NonPublic);
        var cloudinary = Assert.IsType<Cloudinary>(field?.GetValue(service));

        return cloudinary.Api.Account;
    }
}
