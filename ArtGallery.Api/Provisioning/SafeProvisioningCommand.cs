using ArtGallery.Api.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ArtGallery.Api.Provisioning;

internal static class SafeProvisioningCommand
{
    private const string AdminRoleName = "Admin";
    private const string AdminEmail = "admin@artgallery.local";
    private const string CustomerEmail = "usertest@artgallery.local";

    public static Task<int> RunAdminAsync(
        IServiceProvider services,
        IConfiguration configuration,
        TextReader input,
        TextWriter output,
        Func<string> readPasswordWithoutEcho) =>
        RunGuardedAsync(services, configuration, input, output, async (users, roles) =>
        {
            await output.WriteAsync("Admin email: ");
            await output.FlushAsync();
            var email = (await input.ReadLineAsync())?.Trim();
            if (string.IsNullOrWhiteSpace(email))
            {
                await output.WriteLineAsync("An email address is required.");
                return 2;
            }

            if (await users.FindByEmailAsync(email) is not null)
            {
                await output.WriteLineAsync("An account with that email already exists; its password and roles were not changed.");
                return 1;
            }

            await output.WriteAsync("Admin password: ");
            await output.FlushAsync();
            var password = readPasswordWithoutEcho();
            await output.WriteAsync("Confirm admin password: ");
            await output.FlushAsync();
            if (!string.Equals(password, readPasswordWithoutEcho(), StringComparison.Ordinal))
            {
                await output.WriteLineAsync("The passwords do not match. No user was created.");
                return 2;
            }

            if (!await EnsureAdminRoleAsync(roles, output))
            {
                return 1;
            }

            var user = new ApplicationUser
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                LockoutEnabled = true
            };
            var createResult = await users.CreateAsync(user, password);
            if (!createResult.Succeeded)
            {
                await WriteIdentityErrorsAsync(output, "Could not create the Admin user", createResult);
                return 1;
            }

            var roleResult = await users.AddToRoleAsync(user, AdminRoleName);
            if (!roleResult.Succeeded)
            {
                await WriteIdentityErrorsAsync(output, "Could not assign the Admin role", roleResult);
                return 1;
            }

            if (!await users.IsInRoleAsync(user, AdminRoleName))
            {
                await output.WriteLineAsync("Admin role membership could not be verified.");
                return 1;
            }

            await output.WriteLineAsync("Admin user created successfully.");
            await output.WriteLineAsync("Admin role membership verified.");
            return 0;
        });

    public static Task<int> RunInitialAccountsAsync(
        IServiceProvider services,
        IConfiguration configuration,
        TextReader input,
        TextWriter output,
        Func<string> readPasswordWithoutEcho) =>
        RunGuardedAsync(services, configuration, input, output, async (users, roles) =>
        {
            if (!await EnsureAdminRoleAsync(roles, output))
            {
                return 1;
            }

            if (!await ProvisionAccountAsync(users, AdminEmail, assignAdminRole: true, input, output, readPasswordWithoutEcho))
            {
                return 1;
            }

            if (!await ProvisionAccountAsync(users, CustomerEmail, assignAdminRole: false, input, output, readPasswordWithoutEcho))
            {
                return 1;
            }

            var adminVerified = await VerifyAccountAsync(users, AdminEmail, mustHaveAdminRole: true, output);
            var customerVerified = await VerifyAccountAsync(users, CustomerEmail, mustHaveAdminRole: false, output);
            return adminVerified && customerVerified ? 0 : 1;
        });

    private static async Task<int> RunGuardedAsync(
        IServiceProvider services,
        IConfiguration configuration,
        TextReader input,
        TextWriter output,
        Func<UserManager<ApplicationUser>, RoleManager<IdentityRole<Guid>>, Task<int>> provision)
    {
        var target = await ProvisioningDatabaseTarget.ResolveAndConfirmAsync(configuration, input, output);
        if (target is null)
        {
            return 2;
        }

        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var databaseSession = scope.ServiceProvider.GetRequiredService<IProvisioningDatabaseSession>();
        IProvisioningTransaction? transaction = null;
        var exitCode = 1;

        try
        {
            transaction = await databaseSession.BeginAsync(target);
            var result = await provision(users, roles);
            if (result == 0)
            {
                await transaction.CommitAsync();
                exitCode = 0;
            }
            else
            {
                await transaction.RollbackAsync();
                exitCode = result;
            }
        }
        catch (Exception exception)
        {
            if (exception is ProvisioningDatabaseStartupException startupFailure)
            {
                await output.WriteLineAsync(ProvisioningStartupDiagnostics.Format(startupFailure));
                foreach (var cleanupFailure in startupFailure.CleanupFailures)
                {
                    await output.WriteLineAsync(ProvisioningStartupDiagnostics.FormatCleanupFailure(cleanupFailure));
                }

                exitCode = 1;
            }
            else
            {
                var rollbackFailed = false;
                if (transaction is not null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch (Exception rollbackException)
                    {
                        rollbackFailed = true;
                        await output.WriteLineAsync(
                            $"Transaction rollback failed ({rollbackException.GetType().Name}); verify the database state before retrying.");
                    }
                }

                await output.WriteLineAsync(
                    $"Provisioning failed ({exception.GetType().Name}); {(rollbackFailed ? "database state may be partial" : "the transaction was rolled back or no transaction began")}. No password or connection details were written.");
                exitCode = 1;
            }
        }

        if (transaction is not null)
        {
            try
            {
                await transaction.DisposeAsync();
            }
            catch (Exception exception)
            {
                await output.WriteLineAsync(
                    $"Transaction disposal failed ({exception.GetType().Name}); verify database state before retrying.");
                exitCode = 1;
            }
        }

        return exitCode;
    }

    private static async Task<bool> EnsureAdminRoleAsync(
        RoleManager<IdentityRole<Guid>> roles,
        TextWriter output)
    {
        if (await roles.RoleExistsAsync(AdminRoleName))
        {
            await output.WriteLineAsync("Admin role already exists.");
            return true;
        }

        var result = await roles.CreateAsync(new IdentityRole<Guid>(AdminRoleName));
        if (!result.Succeeded)
        {
            await WriteIdentityErrorsAsync(output, "Could not create the Admin role", result);
            return false;
        }

        await output.WriteLineAsync("Admin role created.");
        return true;
    }

    private static async Task<bool> ProvisionAccountAsync(
        UserManager<ApplicationUser> users,
        string email,
        bool assignAdminRole,
        TextReader input,
        TextWriter output,
        Func<string> readPasswordWithoutEcho)
    {
        var existingUser = await users.FindByEmailAsync(email);
        if (existingUser is not null)
        {
            await output.WriteLineAsync($"{email} already exists; its password and roles were not changed.");
            return true;
        }

        await output.WriteLineAsync($"Creating {email}.");
        await output.WriteAsync($"Password for {email}: ");
        await output.FlushAsync();
        var password = readPasswordWithoutEcho();
        await output.WriteAsync($"Confirm password for {email}: ");
        await output.FlushAsync();
        if (!string.Equals(password, readPasswordWithoutEcho(), StringComparison.Ordinal))
        {
            await output.WriteLineAsync($"Passwords did not match; {email} was not created.");
            return false;
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            LockoutEnabled = true
        };
        var createResult = await users.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            await WriteIdentityErrorsAsync(output, $"Could not create {email}", createResult);
            return false;
        }

        if (assignAdminRole)
        {
            var roleResult = await users.AddToRoleAsync(user, AdminRoleName);
            if (!roleResult.Succeeded)
            {
                await WriteIdentityErrorsAsync(output, "Could not assign the Admin role", roleResult);
                return false;
            }

            if (!await users.IsInRoleAsync(user, AdminRoleName))
            {
                await output.WriteLineAsync("Admin role membership could not be verified.");
                return false;
            }
        }

        await output.WriteLineAsync($"{email} created successfully.");
        return true;
    }

    private static async Task<bool> VerifyAccountAsync(
        UserManager<ApplicationUser> users,
        string email,
        bool mustHaveAdminRole,
        TextWriter output)
    {
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            await output.WriteLineAsync($"Verification failed: {email} does not exist.");
            return false;
        }

        var isAdmin = await users.IsInRoleAsync(user, AdminRoleName);
        var isLockedOut = await users.IsLockedOutAsync(user);
        if ((mustHaveAdminRole != isAdmin) || isLockedOut)
        {
            await output.WriteLineAsync(
                $"Verification failed: {email} role/lockout state does not match the requested state; existing account was not changed.");
            return false;
        }

        await output.WriteLineAsync(
            $"Verified {email}: {(isAdmin ? "Admin role assigned" : "not an Admin")}; account is not locked out.");
        return true;
    }

    private static async Task WriteIdentityErrorsAsync(TextWriter output, string heading, IdentityResult result)
    {
        await output.WriteLineAsync(heading + ":");
        foreach (var error in result.Errors)
        {
            await output.WriteLineAsync($"- {error.Code}: {error.Description}");
        }
    }
}
