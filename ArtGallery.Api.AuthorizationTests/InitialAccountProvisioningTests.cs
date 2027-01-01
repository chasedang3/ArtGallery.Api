using ArtGallery.Api.Data;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Provisioning;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class InitialAccountProvisioningTests
{
    private const string DefaultRootCertificate = "__USE_TEST_ASSEMBLY__";
    private const string AdminEmail = "admin@artgallery.local";
    private const string CustomerEmail = "usertest@artgallery.local";
    private const string StrongPassword = "Good-Strong12!";
    private const string TestHost = "db.abcdefghijklmnopqrst.supabase.co";

    [Fact]
    public async Task Initial_accounts_are_created_only_after_target_confirmation()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var passwordsRead = 0;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            () =>
            {
                passwordsRead++;
                return StrongPassword;
            });

        Assert.True(exitCode == 0, output.ToString());
        Assert.Equal(4, passwordsRead);
        Assert.Contains($"Host: {TestHost}", output.ToString());
        Assert.Contains("Port: 5432", output.ToString());
        Assert.Contains("Database: artgallery", output.ToString());
        Assert.Contains("SSL mode: VerifyFull", output.ToString());
        Assert.DoesNotContain("db-user", output.ToString());
        Assert.DoesNotContain("db-secret", output.ToString());
        Assert.DoesNotContain(StrongPassword, output.ToString());

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = await users.FindByEmailAsync(AdminEmail);
        var customer = await users.FindByEmailAsync(CustomerEmail);
        Assert.NotNull(admin);
        Assert.NotNull(customer);
        Assert.True(await users.IsInRoleAsync(admin, "Admin"));
        Assert.False(await users.IsInRoleAsync(customer, "Admin"));
        Assert.Equal(1, factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().LastTransaction!.DisposeCount);
        Assert.True(admin.LockoutEnabled);
        Assert.True(customer.LockoutEnabled);
        Assert.False(await users.IsLockedOutAsync(admin));
        Assert.False(await users.IsLockedOutAsync(customer));
        Assert.True(await users.CheckPasswordAsync(admin, StrongPassword));
        Assert.True(await users.CheckPasswordAsync(customer, StrongPassword));
    }

    [Fact]
    public async Task Admin_command_rejects_unconfirmed_target_before_identity_operations()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunAdminAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader("artgallery\n"),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested before confirmation."));

        Assert.Equal(2, exitCode);
        Assert.Contains("endpoint confirmation did not match", output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        var users = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        Assert.Null(users.FindByEmail(AdminEmail));
        Assert.Null(users.FindByEmail(CustomerEmail));
    }

    [Theory]
    [InlineData("Require")]
    [InlineData("VerifyCA")]
    [InlineData("Disable")]
    [InlineData("Prefer")]
    public async Task Non_VerifyFull_ssl_modes_are_rejected(string sslMode)
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(sslMode: sslMode),
            new StringReader(ConfirmationInput()),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested for a rejected target."));

        Assert.Equal(2, exitCode);
        Assert.Contains("TLS settings do not match", output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
    }

    [Theory]
    [InlineData(6543)]
    [InlineData(5433)]
    public async Task Non_approved_port_is_rejected_before_database_session_or_identity_write(int port)
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(port: port),
            new StringReader($"{TestHost}:{port}/artgallery|SslMode=VerifyFull{Environment.NewLine}"),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested for a rejected target."));

        Assert.Equal(2, exitCode);
        Assert.Contains("do not match the approved target policy", output.ToString());
        Assert.Equal(0, factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().BeginCount);
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(AdminEmail));
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(CustomerEmail));
    }

    [Fact]
    public async Task Port_5432_is_accepted_for_an_exactly_allowed_pooler_host()
    {
        var host = "aws-0-ap-southeast-1.pooler.supabase.com";
        var configuration = CreateConfiguration(host: host, port: 5432, allowedHost: host);
        var output = new StringWriter();
        var expectedConfirmation = $"{host}:5432/artgallery|SslMode=VerifyFull";

        var target = await ProvisioningDatabaseTarget.ResolveAndConfirmAsync(
            configuration,
            new StringReader(expectedConfirmation + Environment.NewLine),
            output);

        Assert.NotNull(target);
        Assert.Equal(host, target.Host);
        Assert.Equal(5432, target.Port);
        Assert.Contains($"Host: {host}", output.ToString());
    }

    [Fact]
    public async Task Provisioning_rejects_port_6543_without_restricting_the_shared_application_connection_builder()
    {
        const string host = "aws-0-ap-southeast-1.pooler.supabase.com";
        var configuration = CreateConfiguration(host: host, port: 6543, allowedHost: host);
        var applicationConnection = DatabaseConnectionConfiguration.CreateBuilder(configuration);
        var output = new StringWriter();

        var target = await ProvisioningDatabaseTarget.ResolveAndConfirmAsync(
            configuration,
            new StringReader($"{host}:6543/artgallery|SslMode=VerifyFull{Environment.NewLine}"),
            output);

        Assert.Equal(6543, applicationConnection.Port);
        Assert.Null(target);
        Assert.Contains("do not match the approved target policy", output.ToString());
    }

    [Fact]
    public async Task Both_provisioning_entry_points_reject_port_6543_before_startup_or_identity_operations()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var configuration = CreateConfiguration(port: 6543);
        var output = new StringWriter();
        Func<string> rejectedPasswordReader = () => throw new InvalidOperationException("Password input must not run for a rejected port.");

        var initialAccountsExitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            configuration,
            new StringReader($"{TestHost}:6543/artgallery|SslMode=VerifyFull{Environment.NewLine}"),
            output,
            rejectedPasswordReader);
        var adminExitCode = await SafeProvisioningCommand.RunAdminAsync(
            factory.Services,
            configuration,
            new StringReader($"{TestHost}:6543/artgallery|SslMode=VerifyFull{Environment.NewLine}new-admin@example.invalid{Environment.NewLine}"),
            output,
            rejectedPasswordReader);

        Assert.Equal(2, initialAccountsExitCode);
        Assert.Equal(2, adminExitCode);
        Assert.Equal(0, factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().BeginCount);
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        var users = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        Assert.Null(users.FindByEmail(AdminEmail));
        Assert.Null(users.FindByEmail(CustomerEmail));
    }

    [Fact]
    public async Task Configured_root_certificate_is_applied_to_the_confirmed_npgsql_target()
    {
        var rootCertificate = typeof(InitialAccountProvisioningTests).Assembly.Location;
        var configuration = CreateConfiguration(rootCertificate: rootCertificate);
        var expectedConfirmation = $"{TestHost}:5432/artgallery|SslMode=VerifyFull";
        var target = await ProvisioningDatabaseTarget.ResolveAndConfirmAsync(
            configuration,
            new StringReader(expectedConfirmation + Environment.NewLine),
            TextWriter.Null);

        Assert.NotNull(target);
        Assert.Equal(rootCertificate, target.RootCertificate);
        var activeConnection = DatabaseConnectionConfiguration.CreateBuilder(configuration);
        Assert.True(target.Matches(activeConnection));

        activeConnection.RootCertificate = "different-root-ca.crt";
        Assert.False(target.Matches(activeConnection));
    }

    [Fact]
    public async Task Trust_server_certificate_true_is_rejected_before_identity_operations()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(trustServerCertificate: true),
            new StringReader(ConfirmationInput()),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested for an untrusted target."));

        Assert.Equal(2, exitCode);
        Assert.Contains("TLS settings do not match", output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        var users = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        Assert.Null(users.FindByEmail(AdminEmail));
        Assert.Null(users.FindByEmail(CustomerEmail));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("missing-test-root-ca.crt")]
    public async Task Missing_or_invalid_root_certificate_is_rejected_before_identity_operations(string? rootCertificate)
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(rootCertificate: rootCertificate),
            new StringReader(ConfirmationInput()),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested without a valid Root CA."));

        Assert.Equal(2, exitCode);
        Assert.Contains("TLS settings do not match", output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        var users = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        Assert.Null(users.FindByEmail(AdminEmail));
        Assert.Null(users.FindByEmail(CustomerEmail));
    }

    [Theory]
    [InlineData("untrusted.example,db.abcdefghijklmnopqrst.supabase.co")]
    [InlineData("db.abcdefghijklmnopqrst.supabase.co,")]
    [InlineData("db.bad project.supabase.co")]
    [InlineData("127.0.0.1")]
    public async Task Multi_host_ambiguous_malformed_and_ip_hosts_are_rejected(string host)
    {
        var output = new StringWriter();
        var target = await ProvisioningDatabaseTarget.ResolveAndConfirmAsync(
            CreateConfiguration(host: host),
            new StringReader(ConfirmationInput()),
            output);

        Assert.Null(target);
        Assert.Contains("do not match the approved target policy", output.ToString());
    }

    [Fact]
    public async Task Exact_endpoint_confirmation_is_required_instead_of_database_name_only()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader("artgallery\n"),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested before confirmation."));

        Assert.Equal(2, exitCode);
        Assert.Contains(ConfirmationInput().Trim(), output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
    }

    [Fact]
    public async Task Missing_production_configuration_fails_closed_before_database_or_identity_operations()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();
        var configuration = new ConfigurationBuilder().Build();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            configuration,
            new StringReader(string.Empty),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested without Production configuration."));

        Assert.Equal(2, exitCode);
        Assert.Contains("ConnectionStrings:DefaultConnection is not configured", output.ToString());
        Assert.Equal(0, factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().BeginCount);
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(AdminEmail));
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(CustomerEmail));
    }

    [Fact]
    public void Shared_database_builder_rejects_missing_required_connection_configuration()
    {
        var configuration = new ConfigurationBuilder().Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => DatabaseConnectionConfiguration.CreateBuilder(configuration));

        Assert.Equal("ConnectionStrings:DefaultConnection is not configured.", exception.Message);
    }

    [Fact]
    public async Task Missing_allowed_production_hostname_fails_closed_before_database_session()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(allowedHost: string.Empty),
            new StringReader(ConfirmationInput()),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested without an allowed hostname."));

        Assert.Equal(2, exitCode);
        Assert.Contains("do not match the approved target policy", output.ToString());
        Assert.Equal(0, factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().BeginCount);
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
    }

    [Fact]
    public async Task Valid_but_unapproved_hostname_is_rejected_before_database_session()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        const string differentSupabaseHost = "aws-0-ap-southeast-1.pooler.supabase.com";
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(host: differentSupabaseHost, allowedHost: TestHost),
            new StringReader($"{differentSupabaseHost}:5432/artgallery|SslMode=VerifyFull{Environment.NewLine}"),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested for an unapproved hostname."));

        Assert.Equal(2, exitCode);
        Assert.Contains("do not match the approved target policy", output.ToString());
        Assert.Equal(0, factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().BeginCount);
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
    }

    [Fact]
    public async Task Opened_endpoint_mismatch_aborts_before_identity_writes()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().RejectBegin = true;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested before endpoint verification."));

        Assert.Equal(1, exitCode);
        Assert.Equal(1, factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().BeginCount);
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(AdminEmail));
    }

    [Fact]
    public async Task Startup_failure_reports_sanitized_diagnostic_without_invoking_provisioning()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var postgresException = new PostgresException(
            "Authentication failed for user \"private-user\" token=private-token",
            "ERROR",
            "ERROR",
            "28P01");
        var originalException = new NpgsqlException("Connection startup failed.", postgresException);
        factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().BeginFailure =
            new ProvisioningDatabaseStartupException(
                ProvisioningStartupStage.OpeningPostgreSqlConnection,
                originalException,
                rollbackAttempted: false,
                rollbackSucceeded: false,
                transactionDisposeAttempted: false,
                transactionDisposeSucceeded: false,
                connectionCloseAttempted: true,
                connectionCloseSucceeded: true,
                cleanupFailures: []);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            () => throw new InvalidOperationException("Passwords must not be requested after startup failure."));

        Assert.Equal(1, exitCode);
        Assert.Contains("OpeningPostgreSqlConnection", output.ToString());
        Assert.Contains("NpgsqlException=NpgsqlException", output.ToString());
        Assert.Contains("SQLSTATE=28P01", output.ToString());
        Assert.DoesNotContain("private-user", output.ToString());
        Assert.DoesNotContain("private-token", output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(AdminEmail));
    }

    [Fact]
    public async Task Rollback_failure_is_reported_and_transaction_is_still_disposed()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        userStore.FailRoleAssignment = true;
        var session = factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>();
        session.FailRollback = true;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            () => StrongPassword);

        Assert.Equal(1, exitCode);
        Assert.Contains("Transaction rollback failed", output.ToString());
        Assert.Contains("database state may be partial", output.ToString());
        Assert.DoesNotContain("the transaction was rolled back", output.ToString());
        Assert.Equal(1, session.LastTransaction!.DisposeCount);
    }

    [Fact]
    public async Task Admin_role_assignment_failure_rolls_back_new_user_and_role()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FailRoleAssignment = true;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            () => StrongPassword);

        Assert.Equal(1, exitCode);
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(AdminEmail));
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Contains("transaction was rolled back", output.ToString());
    }

    [Fact]
    public async Task Customer_creation_failure_rolls_back_admin_and_retry_succeeds_without_duplicates()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var roleStore = factory.Services.GetRequiredService<InMemoryIdentityRoleStore>();
        userStore.FailCreateForEmail = CustomerEmail;
        var output = new StringWriter();

        var firstRun = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            () => StrongPassword);

        Assert.Equal(1, firstRun);
        Assert.Null(userStore.FindByEmail(AdminEmail));
        Assert.Null(userStore.FindByEmail(CustomerEmail));
        Assert.Empty(roleStore.Roles);

        userStore.FailCreateForEmail = null;
        var retryOutput = new StringWriter();
        var retry = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            retryOutput,
            () => StrongPassword);

        Assert.Equal(0, retry);
        Assert.NotNull(userStore.FindByEmail(AdminEmail));
        Assert.NotNull(userStore.FindByEmail(CustomerEmail));
        Assert.Single(roleStore.Roles);
        Assert.Equal(2, factory.Services.GetRequiredService<InMemoryProvisioningDatabaseSession>().BeginCount);
    }

    [Fact]
    public async Task Invalid_database_target_aborts_before_creating_admin_role_or_reading_passwords()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var passwordsRead = 0;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(database: "not-artgallery"),
            new StringReader("artgallery\n"),
            output,
            () =>
            {
                passwordsRead++;
                return StrongPassword;
            });

        Assert.Equal(2, exitCode);
        Assert.Equal(0, passwordsRead);
        Assert.Contains("do not match the approved target policy", output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
    }

    [Fact]
    public async Task Unexpected_host_aborts_before_creating_admin_role_or_reading_passwords()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var passwordsRead = 0;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(host: "db.example.invalid"),
            new StringReader("artgallery\n"),
            output,
            () =>
            {
                passwordsRead++;
                return StrongPassword;
            });

        Assert.Equal(2, exitCode);
        Assert.Equal(0, passwordsRead);
        Assert.Contains("do not match the approved target policy", output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(AdminEmail));
    }

    [Fact]
    public async Task Unconfirmed_target_aborts_before_creating_admin_role_or_accounts()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var passwordsRead = 0;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader("artgallery\n"),
            output,
            () =>
            {
                passwordsRead++;
                return StrongPassword;
            });

        Assert.Equal(2, exitCode);
        Assert.Equal(0, passwordsRead);
        Assert.Contains("endpoint confirmation did not match", output.ToString());
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(AdminEmail));
        Assert.Null(factory.Services.GetRequiredService<InMemoryIdentityUserStore>().FindByEmail(CustomerEmail));
    }

    [Fact]
    public async Task Existing_accounts_are_reported_without_password_or_role_changes()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var existingAdmin = userStore.AddUser(AdminEmail, StrongPassword, "Admin");
        var existingCustomer = userStore.AddUser(CustomerEmail, StrongPassword, "Customer");
        var adminHash = existingAdmin.PasswordHash;
        var customerHash = existingCustomer.PasswordHash;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            () => throw new InvalidOperationException("No password should be requested for existing accounts."));

        Assert.Equal(0, exitCode);
        Assert.Contains("password and roles were not changed", output.ToString());
        Assert.Equal(adminHash, existingAdmin.PasswordHash);
        Assert.Equal(customerHash, existingCustomer.PasswordHash);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await users.IsInRoleAsync(existingAdmin, "Admin"));
        Assert.False(await users.IsInRoleAsync(existingCustomer, "Admin"));
    }

    [Fact]
    public async Task Existing_customer_with_admin_role_is_not_modified_and_verification_fails()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var existingAdmin = userStore.AddUser(AdminEmail, StrongPassword, "Admin");
        var existingCustomer = userStore.AddUser(CustomerEmail, StrongPassword, "Admin");
        var originalCustomerHash = existingCustomer.PasswordHash;
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            () => throw new InvalidOperationException("No password should be requested for existing accounts."));

        Assert.Equal(1, exitCode);
        Assert.Contains("Verification failed", output.ToString());
        Assert.Equal(originalCustomerHash, existingCustomer.PasswordHash);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await users.IsInRoleAsync(existingAdmin, "Admin"));
        Assert.True(await users.IsInRoleAsync(existingCustomer, "Admin"));
    }

    [Fact]
    public async Task Identity_password_policy_rejects_weak_admin_password_without_creating_accounts()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var passwords = new Queue<string>(["weak", "weak"]);
        var output = new StringWriter();

        var exitCode = await SafeProvisioningCommand.RunInitialAccountsAsync(
            factory.Services,
            CreateConfiguration(),
            new StringReader(ConfirmationInput()),
            output,
            passwords.Dequeue);

        Assert.Equal(1, exitCode);
        Assert.Contains("PasswordTooShort", output.ToString());
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        Assert.Null(userStore.FindByEmail(AdminEmail));
        Assert.Null(userStore.FindByEmail(CustomerEmail));
        Assert.Empty(factory.Services.GetRequiredService<InMemoryIdentityRoleStore>().Roles);
    }

    private static IConfiguration CreateConfiguration(
        string host = TestHost,
        string database = "artgallery",
        string sslMode = "VerifyFull",
        int port = 5432,
        string? rootCertificate = DefaultRootCertificate,
        bool trustServerCertificate = false,
        string? allowedHost = null)
    {
        if (rootCertificate == DefaultRootCertificate)
        {
            rootCertificate = typeof(InitialAccountProvisioningTests).Assembly.Location;
        }

        var settings = new Dictionary<string, string?>
        {
                ["ConnectionStrings:DefaultConnection"] =
                    $"Host={host};Port={port};Database={database};Username=db-user;Password=db-secret;SSL Mode={sslMode}",
                ["Database:RootCertificate"] = rootCertificate,
                ["Provisioning:AllowedDatabaseHost"] = allowedHost ?? host
        };

        if (trustServerCertificate)
        {
            settings["ConnectionStrings:DefaultConnection"] += ";Trust Server Certificate=true";
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
    }

    private static string ConfirmationInput() =>
        $"{TestHost}:5432/artgallery|SslMode=VerifyFull{Environment.NewLine}";
}