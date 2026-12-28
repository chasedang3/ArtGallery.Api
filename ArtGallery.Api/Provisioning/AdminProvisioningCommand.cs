using ArtGallery.Api.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ArtGallery.Api.Provisioning;

public static class AdminProvisioningCommand
{
    private const string AdminRoleName = "Admin";

    public static async Task<int> RunAsync(
        IServiceProvider services,
        TextReader input,
        TextWriter output,
        Func<string> readPasswordWithoutEcho)
    {
        using var scope = services.CreateScope();
        UserManager<ApplicationUser>? userManager = null;
        ApplicationUser? createdUser = null;

        try
        {
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

            var roleAlreadyExisted = await roleManager.RoleExistsAsync(AdminRoleName);
            if (!roleAlreadyExisted)
            {
                var roleResult = await roleManager.CreateAsync(new IdentityRole<Guid>(AdminRoleName));
                if (!roleResult.Succeeded)
                {
                    await WriteIdentityErrorsAsync(output, "Could not create the Admin role", roleResult);
                    return 1;
                }
            }

            await output.WriteLineAsync(roleAlreadyExisted
                ? "Admin role already exists."
                : "Admin role created.");

            await output.WriteAsync("Admin email: ");
            await output.FlushAsync();
            var email = (await input.ReadLineAsync())?.Trim();
            if (string.IsNullOrWhiteSpace(email))
            {
                await output.WriteLineAsync("An email address is required.");
                return 2;
            }

            await output.WriteAsync("Admin password: ");
            await output.FlushAsync();
            var password = readPasswordWithoutEcho();

            await output.WriteAsync("Confirm admin password: ");
            await output.FlushAsync();
            var passwordConfirmation = readPasswordWithoutEcho();

            if (!string.Equals(password, passwordConfirmation, StringComparison.Ordinal))
            {
                await output.WriteLineAsync("The passwords do not match. No user was created.");
                return 2;
            }

            var existingUser = await userManager.FindByEmailAsync(email);
            if (existingUser is not null)
            {
                await output.WriteLineAsync(
                    "An account with that email already exists. Provisioning stopped; the account and its roles were not changed.");
                return 1;
            }

            var user = new ApplicationUser
            {
                UserName = email,
                Email = email
            };

            var createResult = await userManager.CreateAsync(user, password);
            if (!createResult.Succeeded)
            {
                await WriteIdentityErrorsAsync(output, "Could not create the Admin user", createResult);
                return 1;
            }

            createdUser = user;

            var addToRoleResult = await userManager.AddToRoleAsync(user, AdminRoleName);
            if (!addToRoleResult.Succeeded)
            {
                await WriteIdentityErrorsAsync(output, "Could not assign the Admin role", addToRoleResult);
                await CleanupCreatedUserAsync(userManager, user, output);
                return 1;
            }

            if (!await userManager.IsInRoleAsync(user, AdminRoleName))
            {
                await output.WriteLineAsync(
                    "Admin role membership could not be verified. The newly created user will be removed.");
                await CleanupCreatedUserAsync(userManager, user, output);
                return 1;
            }

            createdUser = null;
            await output.WriteLineAsync("Admin user created successfully.");
            await output.WriteLineAsync("Admin role membership verified.");
            return 0;
        }
        catch (Exception exception)
        {
            await output.WriteLineAsync(
                $"Admin provisioning failed ({exception.GetType().Name}). Check the database connection and Identity configuration.");

            if (createdUser is not null && userManager is not null)
            {
                await CleanupCreatedUserAsync(userManager, createdUser, output);
            }

            return 1;
        }
    }

    private static async Task CleanupCreatedUserAsync(
        UserManager<ApplicationUser> userManager,
        ApplicationUser user,
        TextWriter output)
    {
        try
        {
            var deleteResult = await userManager.DeleteAsync(user);
            if (deleteResult.Succeeded)
            {
                await output.WriteLineAsync("Cleanup succeeded: the newly created user was removed.");
                return;
            }

            await WriteIdentityErrorsAsync(output, "Cleanup failed while removing the newly created user", deleteResult);
        }
        catch (Exception exception)
        {
            await output.WriteLineAsync(
                $"Cleanup failed ({exception.GetType().Name}); the newly created user may need manual review.");
        }
    }

    private static async Task WriteIdentityErrorsAsync(
        TextWriter output,
        string heading,
        IdentityResult result)
    {
        await output.WriteLineAsync(heading + ":");
        foreach (var error in result.Errors)
        {
            await output.WriteLineAsync($"- {error.Code}: {error.Description}");
        }
    }
}
