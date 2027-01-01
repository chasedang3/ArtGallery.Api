using ArtGallery.Api.Data;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Provisioning;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System.Data;
using System.Net;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class PostgresIdentityIntegrationTests
{
    private const string ConnectionEnvironmentVariable = "ARTGALLERY_TEST_POSTGRES";
    private const string StrongPassword = "Phase215-Integration12!";

    private static readonly HashSet<string> AllowedTestDatabases = new(StringComparer.Ordinal)
    {
        "artgallery_phase215_test",
        "artgallery_integration_test"
    };

    [Fact]
    public async Task Identity_schema_and_migration_history_are_usable()
    {
        using var services = await CreateServicesAsync();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var applied = (await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("20261228083707_IdentityFoundation", applied);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));

        var tableNames = await ReadColumnAsync(
            db,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'");
        foreach (var table in new[]
        {
            "AspNetUsers", "AspNetRoles", "AspNetUserRoles", "AspNetRoleClaims",
            "AspNetUserClaims", "AspNetUserLogins", "AspNetUserTokens"
        })
        {
            Assert.Contains(table, tableNames);
        }

        var userColumns = await ReadColumnAsync(
            db,
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'AspNetUsers'");
        Assert.Contains("Id", userColumns);
        Assert.Contains("NormalizedEmail", userColumns);
        Assert.Contains("PasswordHash", userColumns);

        var userIndexes = await ReadColumnAsync(
            db,
            "SELECT indexname FROM pg_indexes WHERE schemaname = 'public' AND tablename = 'AspNetUsers'");
        Assert.Contains("PK_AspNetUsers", userIndexes);
        Assert.Contains("EmailIndex", userIndexes);
        Assert.Contains("UserNameIndex", userIndexes);

        _ = await db.Users.CountAsync(TestContext.Current.CancellationToken);
        _ = await db.Roles.CountAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task UserManager_creates_persists_and_reloads_a_user()
    {
        using var services = await CreateServicesAsync();
        var userId = Guid.NewGuid();
        var email = NewEmail();

        try
        {
            using (var scope = services.CreateScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var user = NewUser(userId, email);
                var result = await manager.CreateAsync(user, StrongPassword);
                AssertIdentitySuccess(result);
                Assert.NotEqual(StrongPassword, user.PasswordHash);
            }

            using var reloadScope = services.CreateScope();
            var reloadManager = reloadScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var reloaded = await reloadManager.FindByEmailAsync(email);
            Assert.NotNull(reloaded);
            Assert.Equal(userId, reloaded.Id);
            Assert.False(string.IsNullOrWhiteSpace(reloaded.PasswordHash));
            Assert.True(await reloadManager.CheckPasswordAsync(reloaded, StrongPassword));
        }
        finally
        {
            await DeleteUserIfOwnedAsync(services, userId, UserNameFor(userId));
        }
    }

    [Fact]
    public async Task RoleManager_creates_and_reloads_a_role()
    {
        using var services = await CreateServicesAsync();
        var roleId = Guid.NewGuid();
        var roleName = NewRoleName();

        try
        {
            using (var scope = services.CreateScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                var role = new IdentityRole<Guid>(roleName) { Id = roleId };
                AssertIdentitySuccess(await manager.CreateAsync(role));
            }

            using var reloadScope = services.CreateScope();
            var reloadManager = reloadScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            var reloaded = await reloadManager.FindByIdAsync(roleId.ToString("D"));
            Assert.NotNull(reloaded);
            Assert.Equal(roleName, reloaded.Name);
            Assert.Equal(roleId, reloaded.Id);
        }
        finally
        {
            await DeleteRoleIfOwnedAsync(services, roleId);
        }
    }

    [Fact]
    public async Task UserManager_assigns_role_and_membership_survives_a_new_scope()
    {
        using var services = await CreateServicesAsync();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var email = NewEmail();
        var roleName = NewRoleName();

        try
        {
            using (var scope = services.CreateScope())
            {
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                AssertIdentitySuccess(await userManager.CreateAsync(NewUser(userId, email), StrongPassword));
                AssertIdentitySuccess(await roleManager.CreateAsync(new IdentityRole<Guid>(roleName) { Id = roleId }));
                var user = await userManager.FindByIdAsync(userId.ToString("D"));
                Assert.NotNull(user);
                AssertIdentitySuccess(await userManager.AddToRoleAsync(user, roleName));
                Assert.True(await userManager.IsInRoleAsync(user, roleName));
            }

            using var reloadScope = services.CreateScope();
            var reloadManager = reloadScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var reloaded = await reloadManager.FindByIdAsync(userId.ToString("D"));
            Assert.NotNull(reloaded);
            Assert.True(await reloadManager.IsInRoleAsync(reloaded, roleName));
            Assert.Equal(1, await CountMembershipRowsAsync(
                reloadScope.ServiceProvider.GetRequiredService<AppDbContext>(), userId, roleId));
        }
        finally
        {
            await DeleteUserIfOwnedAsync(services, userId, UserNameFor(userId));
            await DeleteRoleIfOwnedAsync(services, roleId);
        }
    }

    [Fact]
    public async Task Removing_role_membership_keeps_the_user_and_role()
    {
        using var services = await CreateServicesAsync();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var email = NewEmail();
        var roleName = NewRoleName();

        try
        {
            using (var scope = services.CreateScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                AssertIdentitySuccess(await users.CreateAsync(NewUser(userId, email), StrongPassword));
                AssertIdentitySuccess(await roles.CreateAsync(new IdentityRole<Guid>(roleName) { Id = roleId }));
                var user = await users.FindByIdAsync(userId.ToString("D"));
                Assert.NotNull(user);
                AssertIdentitySuccess(await users.AddToRoleAsync(user, roleName));
                AssertIdentitySuccess(await users.RemoveFromRoleAsync(user, roleName));
            }

            using var reloadScope = services.CreateScope();
            var userManager = reloadScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roleManager = reloadScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            Assert.NotNull(await userManager.FindByIdAsync(userId.ToString("D")));
            Assert.NotNull(await roleManager.FindByIdAsync(roleId.ToString("D")));
            var reloadedUser = await userManager.FindByIdAsync(userId.ToString("D"));
            Assert.NotNull(reloadedUser);
            Assert.False(await userManager.IsInRoleAsync(reloadedUser, roleName));
            Assert.Equal(0, await CountMembershipRowsAsync(
                reloadScope.ServiceProvider.GetRequiredService<AppDbContext>(), userId, roleId));
        }
        finally
        {
            await DeleteUserIfOwnedAsync(services, userId, UserNameFor(userId));
            await DeleteRoleIfOwnedAsync(services, roleId);
        }
    }

    [Fact]
    public async Task RequireUniqueEmail_rejects_duplicate_normalized_email_at_application_level()
    {
        using var services = await CreateServicesAsync();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var email = NewEmail();
        var secondUserName = $"phase215-duplicate-{secondId:N}";

        try
        {
            using var scope = services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True(users.Options.User.RequireUniqueEmail);
            AssertIdentitySuccess(await users.CreateAsync(NewUser(firstId, email), StrongPassword));

            var duplicate = NewUser(secondId, email.ToUpperInvariant());
            duplicate.UserName = secondUserName;
            var result = await users.CreateAsync(duplicate, StrongPassword);
            Assert.False(result.Succeeded);
            Assert.Contains(result.Errors, error => error.Code == "DuplicateEmail");

            var matching = await users.FindByEmailAsync(email);
            Assert.NotNull(matching);
            Assert.Equal(firstId, matching.Id);
            Assert.Null(await users.FindByIdAsync(secondId.ToString("D")));
        }
        finally
        {
            await DeleteUserIfOwnedAsync(services, secondId, secondUserName);
            await DeleteUserIfOwnedAsync(services, firstId, UserNameFor(firstId));
        }
    }

    [Fact]
    public async Task Explicit_transaction_rollback_removes_only_its_test_role()
    {
        using var services = await CreateServicesAsync();
        var roleId = Guid.NewGuid();
        var roleName = NewRoleName();

        try
        {
            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                AssertIdentitySuccess(await roles.CreateAsync(new IdentityRole<Guid>(roleName) { Id = roleId }));
                await transaction.RollbackAsync(TestContext.Current.CancellationToken);
            }

            using var verifyScope = services.CreateScope();
            var manager = verifyScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            Assert.Null(await manager.FindByIdAsync(roleId.ToString("D")));
        }
        finally
        {
            await DeleteRoleIfOwnedAsync(services, roleId);
        }
    }

    [Fact]
    public async Task Serializable_transaction_is_supported_and_commit_and_rollback_are_observed()
    {
        using var services = await CreateServicesAsync();
        var committedRoleId = Guid.NewGuid();
        var rolledBackRoleId = Guid.NewGuid();

        try
        {
            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                await using var committedTransaction = await db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    TestContext.Current.CancellationToken);
                Assert.Equal(IsolationLevel.Serializable, db.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel);
                AssertIdentitySuccess(await roles.CreateAsync(
                    new IdentityRole<Guid>(NewRoleName()) { Id = committedRoleId }));
                await committedTransaction.CommitAsync(TestContext.Current.CancellationToken);

                await using var rollbackTransaction = await db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    TestContext.Current.CancellationToken);
                AssertIdentitySuccess(await roles.CreateAsync(
                    new IdentityRole<Guid>(NewRoleName()) { Id = rolledBackRoleId }));
                await rollbackTransaction.RollbackAsync(TestContext.Current.CancellationToken);
            }

            using var verifyScope = services.CreateScope();
            var verifyRoles = verifyScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            Assert.NotNull(await verifyRoles.FindByIdAsync(committedRoleId.ToString("D")));
            Assert.Null(await verifyRoles.FindByIdAsync(rolledBackRoleId.ToString("D")));
        }
        finally
        {
            await DeleteRoleIfOwnedAsync(services, rolledBackRoleId);
            await DeleteRoleIfOwnedAsync(services, committedRoleId);
        }
    }

    private static async Task<ServiceProvider> CreateServicesAsync()
    {
        var connectionString = GetSafeTestConnectionString();
        await VerifyConnectedTargetAsync(connectionString);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Password.RequiredUniqueChars = 4;
                options.User.RequireUniqueEmail = true;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddSignInManager()
            .AddEntityFrameworkStores<AppDbContext>();

        var provider = services.BuildServiceProvider(validateScopes: true);
        try
        {
            await VerifyAndInitializeMigrationsAsync(provider);
            return provider;
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
    }

    private static string GetSafeTestConnectionString()
    {
        var raw = Environment.GetEnvironmentVariable(ConnectionEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            Assert.Skip($"Set {ConnectionEnvironmentVariable} to an explicitly configured local dedicated test database to run PostgreSQL integration tests.");
            throw new InvalidOperationException("PostgreSQL integration test configuration is unavailable.");
        }

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(raw);
        }
        catch
        {
            throw new InvalidOperationException($"{ConnectionEnvironmentVariable} is not a valid PostgreSQL connection string. Its value was not displayed.");
        }

        if (string.IsNullOrWhiteSpace(builder.Database) || !AllowedTestDatabases.Contains(builder.Database))
        {
            throw new InvalidOperationException("The PostgreSQL test database name is not in the explicitly allowed dedicated test database list.");
        }

        if (string.IsNullOrWhiteSpace(builder.Host) ||
            !new[] { "localhost", "127.0.0.1", "::1" }.Contains(builder.Host, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("PostgreSQL integration tests accept local loopback hosts only.");
        }

        if (builder.Port is < 1 or > 65535)
        {
            throw new InvalidOperationException("The PostgreSQL test port or host is invalid for an isolated local test target.");
        }

        return builder.ConnectionString;
    }

    private static async Task VerifyConnectedTargetAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        string databaseName;
        IPAddress serverAddress;
        int serverPort;
        try
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT current_database(), inet_server_addr()::text, inet_server_port()",
                connection);
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                throw new InvalidOperationException("PostgreSQL did not return its connected database identity.");
            }

            databaseName = reader.GetString(0);
            serverAddress = IPAddress.Parse(reader.GetString(1));
            serverPort = reader.GetInt32(2);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"Could not verify the local PostgreSQL test target ({exception.GetType().Name}); connection details were not displayed.");
        }

        var expected = new NpgsqlConnectionStringBuilder(connectionString);
        if (!AllowedTestDatabases.Contains(databaseName) ||
            !IPAddress.IsLoopback(serverAddress) ||
            serverPort != expected.Port)
        {
            throw new InvalidOperationException("The connected PostgreSQL server identity did not match the safe local test target.");
        }
    }

    private static async Task VerifyAndInitializeMigrationsAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToHashSet(StringComparer.Ordinal);
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();

        if (applied.Any(migration => !known.Contains(migration)))
        {
            throw new InvalidOperationException("The dedicated database contains migration IDs not present in this project; refusing to alter it.");
        }

        if (applied.Count == 0)
        {
            var publicTableCount = await ReadScalarAsync(
                db,
                "SELECT COUNT(*) FROM pg_catalog.pg_tables WHERE schemaname = 'public'");
            if (publicTableCount != 0)
            {
                throw new InvalidOperationException("The database has public tables but no known migration history; refusing to apply migrations.");
            }

            if (pending.Length == 0)
            {
                throw new InvalidOperationException("No project migrations were discovered for the empty test database.");
            }

            await db.Database.MigrateAsync();
            pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
        }
        else if (pending.Length > 0)
        {
            throw new InvalidOperationException("The dedicated database already has migration history with pending migrations; refusing to update it automatically.");
        }

        if (pending.Length > 0)
        {
            throw new InvalidOperationException("The dedicated test database still has pending migrations after initialization.");
        }
    }

    private static async Task<long> CountMembershipRowsAsync(AppDbContext db, Guid userId, Guid roleId)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM public.\"AspNetUserRoles\" WHERE \"UserId\" = @userId AND \"RoleId\" = @roleId";
        var userParameter = command.CreateParameter();
        userParameter.ParameterName = "userId";
        userParameter.Value = userId;
        command.Parameters.Add(userParameter);
        var roleParameter = command.CreateParameter();
        roleParameter.ParameterName = "roleId";
        roleParameter.Value = roleId;
        command.Parameters.Add(roleParameter);
        if (command.Connection?.State != System.Data.ConnectionState.Open)
        {
            await command.Connection!.OpenAsync();
        }

        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt64(result);
    }

    private static async Task<List<string>> ReadColumnAsync(AppDbContext db, string sql)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        if (command.Connection?.State != System.Data.ConnectionState.Open)
        {
            await command.Connection!.OpenAsync();
        }

        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private static async Task<long> ReadScalarAsync(AppDbContext db, string sql)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        if (command.Connection?.State != System.Data.ConnectionState.Open)
        {
            await command.Connection!.OpenAsync();
        }

        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task DeleteUserIfOwnedAsync(
        IServiceProvider services,
        Guid userId,
        string expectedUserName)
    {
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await manager.FindByIdAsync(userId.ToString("D"));
        if (user is null)
        {
            return;
        }

        Assert.Equal(expectedUserName, user.UserName);
        AssertIdentitySuccess(await manager.DeleteAsync(user));
        Assert.Null(await manager.FindByIdAsync(userId.ToString("D")));
    }

    private static async Task DeleteRoleIfOwnedAsync(
        IServiceProvider services,
        Guid? roleId,
        string expectedName = "phase215-")
    {
        if (roleId is null)
        {
            return;
        }

        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var role = await manager.FindByIdAsync(roleId.Value.ToString("D"));
        if (role is null)
        {
            return;
        }

        var isOwnedRole = expectedName.EndsWith("-", StringComparison.Ordinal)
            ? role.Name?.StartsWith(expectedName, StringComparison.Ordinal) == true
            : string.Equals(role.Name, expectedName, StringComparison.Ordinal);
        Assert.True(isOwnedRole, "Refusing to delete a role whose name does not match this test's ownership marker.");
        AssertIdentitySuccess(await manager.DeleteAsync(role));
        Assert.Null(await manager.FindByIdAsync(roleId.Value.ToString("D")));
    }

    private static ApplicationUser NewUser(Guid id, string email) => new()
    {
        Id = id,
        UserName = UserNameFor(id),
        Email = email
    };

    private static string UserNameFor(Guid id) => $"phase215-user-{id:N}";

    private static string NewEmail() => $"phase215-{Guid.NewGuid():N}@example.invalid";

    private static string NewRoleName() => $"phase215-{Guid.NewGuid():N}";

    private static void AssertIdentitySuccess(IdentityResult result)
    {
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Code)));
    }

}
