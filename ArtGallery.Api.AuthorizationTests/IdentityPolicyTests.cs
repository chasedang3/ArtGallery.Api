using ArtGallery.Api.Entities;
using ArtGallery.Api.Provisioning;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class IdentityPolicyTests
{
    private const string StrongPassword = "Good-Strong12!";

    [Fact]
    public async Task Configured_password_policy_rejects_each_weak_password_and_accepts_a_valid_password()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var passwordOptions = scope.ServiceProvider
            .GetRequiredService<IOptions<IdentityOptions>>()
            .Value.Password;

        Assert.Equal(12, passwordOptions.RequiredLength);
        Assert.True(passwordOptions.RequireDigit);
        Assert.True(passwordOptions.RequireLowercase);
        Assert.True(passwordOptions.RequireUppercase);
        Assert.True(passwordOptions.RequireNonAlphanumeric);
        Assert.Equal(4, passwordOptions.RequiredUniqueChars);

        var rejectedPasswords = new[]
        {
            "A1!bcDef",          // Too short.
            "Abcdefghij!K",      // No digit.
            "ABCDEFGHIJ1!",      // No lowercase.
            "abcdefghij1!",      // No uppercase.
            "Abcdefghij12",      // No non-alphanumeric character.
            "aaaaaaaaaaaa"       // Fewer than four unique characters.
        };

        for (var index = 0; index < rejectedPasswords.Length; index++)
        {
            var user = NewUser($"weak-password-{index}@example.invalid");
            var result = await userManager.CreateAsync(user, rejectedPasswords[index]);
            Assert.False(result.Succeeded);
        }

        var acceptedUser = NewUser("valid-password@example.invalid");
        var acceptedResult = await userManager.CreateAsync(acceptedUser, StrongPassword);
        Assert.True(acceptedResult.Succeeded);
        Assert.NotNull(acceptedUser.PasswordHash);
    }

    [Fact]
    public async Task UserManager_rejects_duplicate_email_after_normalization_without_changing_existing_user()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(scope.ServiceProvider
            .GetRequiredService<IOptions<IdentityOptions>>()
            .Value.User.RequireUniqueEmail);

        var existingUser = NewUser("unique-email@example.invalid");
        var existingCreateResult = await userManager.CreateAsync(existingUser, StrongPassword);
        Assert.True(existingCreateResult.Succeeded);
        var existingHash = existingUser.PasswordHash;
        var normalizedLookup = await userManager.FindByEmailAsync("UNIQUE-EMAIL@EXAMPLE.INVALID");
        Assert.NotNull(normalizedLookup);
        Assert.Equal(existingUser.Id, normalizedLookup.Id);

        var duplicate = NewUser("UNIQUE-EMAIL@EXAMPLE.INVALID");
        Assert.NotEqual(existingUser.Id, duplicate.Id);
        var duplicateResult = await userManager.CreateAsync(duplicate, StrongPassword);

        Assert.False(duplicateResult.Succeeded);
        Assert.Contains(duplicateResult.Errors, error => error.Code == "DuplicateEmail");
        var foundUser = await userManager.FindByEmailAsync("Unique-Email@example.invalid");
        Assert.NotNull(foundUser);
        Assert.Equal(existingUser.Id, foundUser.Id);
        Assert.Equal(existingHash, foundUser.PasswordHash);
    }

    [Fact]
    public async Task Admin_provisioning_stops_for_duplicate_email_without_elevating_existing_user()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var store = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var existingUser = store.AddUser(
            "already-customer@example.invalid",
            StrongPassword,
            "Customer");
        var originalHash = existingUser.PasswordHash;
        var output = new StringWriter();
        var passwordReadCount = 0;

        var exitCode = await SafeProvisioningCommand.RunAdminAsync(
            factory.Services,
            CreateConfiguration(),
            ConfirmedInput("ALREADY-CUSTOMER@EXAMPLE.INVALID"),
            output,
            () =>
            {
                passwordReadCount++;
                return StrongPassword;
            });

        Assert.Equal(1, exitCode);
        Assert.Equal(0, passwordReadCount);
        Assert.Contains("An account with that email already exists", output.ToString());
        Assert.Same(existingUser, store.FindByEmail("already-customer@example.invalid"));
        Assert.Equal(originalHash, existingUser.PasswordHash);
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.DoesNotContain("Admin", await userManager.GetRolesAsync(existingUser));
    }

    [Fact]
    public async Task Admin_provisioning_uses_the_interactive_password_flow_and_current_policy()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();
        var passwordReadCount = 0;

        var exitCode = await SafeProvisioningCommand.RunAdminAsync(
            factory.Services,
            CreateConfiguration(),
            ConfirmedInput("new-admin@example.invalid"),
            output,
            () =>
            {
                passwordReadCount++;
                return StrongPassword;
            });

        Assert.Equal(0, exitCode);
        Assert.Equal(2, passwordReadCount);
        Assert.Contains("Admin user created successfully", output.ToString());
        Assert.Contains("Admin role membership verified", output.ToString());
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var createdUser = await userManager.FindByEmailAsync("new-admin@example.invalid");
        Assert.NotNull(createdUser);
        Assert.True(await userManager.CheckPasswordAsync(createdUser, StrongPassword));
        Assert.True(await userManager.IsInRoleAsync(createdUser, "Admin"));
        Assert.True(await scope.ServiceProvider
            .GetRequiredService<RoleManager<IdentityRole<Guid>>>()
            .RoleExistsAsync("Admin"));
    }

    [Fact]
    public async Task Admin_provisioning_cleans_up_user_when_role_assignment_fails()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var store = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        store.FailRoleAssignment = true;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunAdminAsync(
            factory.Services,
            CreateConfiguration(),
            ConfirmedInput("cleanup-admin@example.invalid"),
            output,
            () => StrongPassword);

        Assert.Equal(1, exitCode);
        Assert.Contains("transaction was rolled back", output.ToString());
        Assert.Null(store.FindByEmail("cleanup-admin@example.invalid"));
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
    }

    private static IConfiguration CreateConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=db.abcdefghijklmnopqrst.supabase.co;Port=5432;Database=artgallery;Username=test-user;Password=test-only;SSL Mode=VerifyFull",
                ["Database:RootCertificate"] = typeof(IdentityPolicyTests).Assembly.Location,
                ["Provisioning:AllowedDatabaseHost"] = "db.abcdefghijklmnopqrst.supabase.co"
            })
            .Build();

    private static StringReader ConfirmedInput(string email) => new(
        $"db.abcdefghijklmnopqrst.supabase.co:5432/artgallery|SslMode=VerifyFull{Environment.NewLine}{email}{Environment.NewLine}");

    private static ApplicationUser NewUser(string email) => new()
    {
        Id = Guid.NewGuid(),
        UserName = email,
        Email = email
    };
}
