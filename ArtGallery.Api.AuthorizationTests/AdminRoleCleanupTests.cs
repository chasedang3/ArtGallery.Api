using ArtGallery.Api.Entities;
using ArtGallery.Api.Provisioning;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class GuardedAdminProvisioningTests
{
    private const string TestHost = "db.abcdefghijklmnopqrst.supabase.co";
    private const string StrongPassword = "Good-Strong12!";

    [Fact]
    public async Task Admin_cli_path_creates_user_and_role_only_after_endpoint_confirmation()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var email = "guarded-admin@example.invalid";
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunAdminAsync(
            factory.Services,
            CreateConfiguration(),
            ConfirmedInput(email),
            output,
            () => StrongPassword);

        Assert.Equal(0, exitCode);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync(email);
        Assert.NotNull(user);
        Assert.True(await users.IsInRoleAsync(user, "Admin"));
        Assert.Single(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.DoesNotContain(StrongPassword, output.ToString());
    }

    [Fact]
    public async Task Admin_cli_path_rolls_back_user_and_role_when_role_assignment_fails()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var users = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        users.FailRoleAssignment = true;
        var email = "role-failure@example.invalid";
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunAdminAsync(
            factory.Services,
            CreateConfiguration(),
            ConfirmedInput(email),
            output,
            () => StrongPassword);

        Assert.Equal(1, exitCode);
        Assert.Null(users.FindByEmail(email));
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Contains("transaction was rolled back", output.ToString());
    }

    [Fact]
    public async Task Wrong_target_is_rejected_before_admin_cli_identity_operations()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunAdminAsync(
            factory.Services,
            CreateConfiguration(host: "db.untrusted.example"),
            new StringReader("ignored\n"),
            output,
            () => throw new InvalidOperationException("Password callback must not run for an invalid target."));

        Assert.Equal(2, exitCode);
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail("ignored"));
    }

    [Fact]
    public void Provisioning_assembly_has_only_the_two_guarded_command_entry_points()
    {
        var assembly = typeof(SafeProvisioningCommand).Assembly;
        Assert.DoesNotContain(assembly.GetTypes(), type => type.Name == "AdminProvisioningCommand");

        var entryPoints = typeof(SafeProvisioningCommand).GetMethods(
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.Equal(2, entryPoints.Length);
        Assert.All(entryPoints, method =>
            Assert.Equal(typeof(IConfiguration), method.GetParameters()[1].ParameterType));
    }

    private static IConfiguration CreateConfiguration(string host = TestHost) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    $"Host={host};Port=5432;Database=artgallery;Username=test-user;Password=test-only;SSL Mode=VerifyFull",
                ["Database:RootCertificate"] = typeof(GuardedAdminProvisioningTests).Assembly.Location,
                ["Provisioning:AllowedDatabaseHost"] = host
            })
            .Build();

    private static StringReader ConfirmedInput(string email) => new(
        $"{TestHost}:5432/artgallery|SslMode=VerifyFull{Environment.NewLine}{email}{Environment.NewLine}");
}
