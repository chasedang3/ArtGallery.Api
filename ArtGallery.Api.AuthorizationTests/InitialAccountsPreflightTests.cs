using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ArtGallery.Api.Data;
using ArtGallery.Api.Provisioning;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class InitialAccountsPreflightTests
{
    private const string ApprovedHost = "aws-1-ap-northeast-1.pooler.supabase.com";
    private const string RootPath = "Database__RootCertificate";
    private const string ConnectionStringKey = "ConnectionStrings__DefaultConnection";
    private const string AllowedHostKey = "Provisioning__AllowedDatabaseHost";
    private const string EnvironmentKey = "ASPNETCORE_ENVIRONMENT";

    [Fact]
    public async Task Missing_production_environment_is_rejected_before_database_access()
    {
        using var variables = ConfigureProcess("Production");
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Development"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Production environment", output.ToString());
        Assert.Contains("SKIPPED|Database connection and account queries", output.ToString());
    }

    [Fact]
    public async Task Missing_process_configuration_is_rejected_before_database_access()
    {
        using var variables = ConfigureProcess("Production", setConnection: false);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Process connection string", output.ToString());
        Assert.DoesNotContain("Host=", output.ToString());
    }

    [Fact]
    public void Shared_builder_rejects_trust_server_certificate_true()
    {
        var connectionString = BuildConnectionString(ApprovedHost, 5432, "artgallery", "VerifyFull", true);

        var exception = Assert.Throws<InvalidOperationException>(
            () => DatabaseConnectionConfiguration.CreateBuilder(CreateBuilderConfiguration(connectionString)));

        Assert.Equal("Trust Server Certificate must not be enabled.", exception.Message);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Shared_builder_sets_effective_trust_server_certificate_false(bool trustValue, bool includeSetting)
    {
        var connectionString = BuildConnectionString(ApprovedHost, 5432, "artgallery", "VerifyFull", trustValue, includeSetting);

        var builder = DatabaseConnectionConfiguration.CreateBuilder(CreateBuilderConfiguration(connectionString));

        Assert.Equal(includeSetting, ProvisioningDatabaseTarget.HasConnectionStringKeyword(
            connectionString,
            "Trust Server Certificate"));
        Assert.False(DatabaseConnectionConfiguration.TrustServerCertificateEnabled(builder));
        Assert.Equal(SslMode.VerifyFull, builder.SslMode);
    }

    [Fact]
    public void Shared_builder_rejects_inline_root_certificate_configuration()
    {
        var connectionString = BuildConnectionString(ApprovedHost, 5432, "artgallery", "VerifyFull", false) +
            ";Root Certificate=other-ca.pem";

        var exception = Assert.Throws<InvalidOperationException>(
            () => DatabaseConnectionConfiguration.CreateBuilder(CreateBuilderConfiguration(connectionString)));

        Assert.Equal("Root Certificate must be configured only through Database:RootCertificate.", exception.Message);
    }

    [Theory]
    [InlineData("wrong.example", 5432, "artgallery", "VerifyFull", false)]
    [InlineData(ApprovedHost, 6543, "artgallery", "VerifyFull", false)]
    [InlineData(ApprovedHost, 5432, "wrong_database", "VerifyFull", false)]
    [InlineData(ApprovedHost, 5432, "artgallery", "Require", false)]
    [InlineData(ApprovedHost, 5432, "artgallery", "VerifyCA", false)]
    [InlineData(ApprovedHost, 5432, "artgallery", "Prefer", false)]
    [InlineData(ApprovedHost, 5432, "artgallery", "Disable", false)]
    [InlineData(ApprovedHost, 5432, "artgallery", "VerifyFull", true)]
    public async Task Invalid_target_or_tls_settings_are_rejected_before_database_access(
        string host,
        int port,
        string database,
        string sslMode,
        bool trustServerCertificate)
    {
        using var variables = ConfigureProcess("Production", host, port, database, sslMode, trustServerCertificate);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(host, port, database, sslMode, trustServerCertificate),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("OVERALL|FAIL", output.ToString());
        Assert.DoesNotContain("Host=", output.ToString());
    }

    [Fact]
    public async Task Missing_allowed_host_configuration_is_rejected_before_database_access()
    {
        using var variables = ConfigureProcess("Production", setAllowedHost: false);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Process approved-host setting", output.ToString());
    }

    [Fact]
    public async Task Non_approved_allowed_host_is_rejected_before_database_access()
    {
        const string unexpectedHost = "other.pooler.supabase.com";
        using var variables = ConfigureProcess("Production", allowedHost: unexpectedHost);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(allowedHost: unexpectedHost),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Approved database host", output.ToString());
        Assert.Contains("PASS|Connection hostname matches required hostname", output.ToString());
        Assert.Contains("FAIL|Allowed hostname matches required hostname", output.ToString());
        Assert.Contains("FAIL|Connection hostname matches allowed hostname", output.ToString());
    }

    [Fact]
    public async Task Incorrect_connection_host_is_reported_separately()
    {
        const string unexpectedHost = "other.pooler.supabase.com";
        using var variables = ConfigureProcess("Production", host: unexpectedHost);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(host: unexpectedHost),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains($"STATUS|Parsed connection hostname|{unexpectedHost}", output.ToString());
        Assert.Contains("FAIL|Connection hostname matches required hostname", output.ToString());
        Assert.Contains("PASS|Allowed hostname matches required hostname", output.ToString());
        Assert.Contains("FAIL|Connection hostname matches allowed hostname", output.ToString());
    }

    [Fact]
    public async Task Both_incorrect_hosts_are_reported_even_when_they_match_each_other()
    {
        const string unexpectedHost = "other.pooler.supabase.com";
        using var variables = ConfigureProcess("Production", host: unexpectedHost, allowedHost: unexpectedHost);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(host: unexpectedHost, allowedHost: unexpectedHost),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Connection hostname matches required hostname", output.ToString());
        Assert.Contains("FAIL|Allowed hostname matches required hostname", output.ToString());
        Assert.Contains("PASS|Connection hostname matches allowed hostname", output.ToString());
    }

    [Fact]
    public async Task Hostname_whitespace_is_reported_without_trimming_values()
    {
        var connectionString = BuildConnectionString($" {ApprovedHost} ", 5432, "artgallery", "VerifyFull", false);
        using var variables = ConfigureProcess("Production", connectionStringOverride: connectionString);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(connectionStringOverride: connectionString),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Connection hostname whitespace", output.ToString());
        Assert.Contains("STATUS|Parsed connection hostname|", output.ToString());
    }

    [Fact]
    public async Task Leading_and_trailing_allowed_hostname_whitespace_is_reported_escaped()
    {
        var paddedHost = $" {ApprovedHost} ";
        using var variables = ConfigureProcess("Production", allowedHost: paddedHost);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(allowedHost: paddedHost),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains($"STATUS|Allowed hostname|\\u0020{ApprovedHost}\\u0020", output.ToString());
        Assert.Contains("FAIL|Allowed hostname whitespace", output.ToString());
    }

    [Fact]
    public async Task Root_ca_path_must_reference_an_existing_file()
    {
        var invalidPath = Path.Combine(Path.GetTempPath(), $"missing-ca-{Guid.NewGuid():N}.pem");
        using var variables = ConfigureProcess("Production", rootCertificatePath: invalidPath);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations, rootValidator: new ApprovedSupabaseRootCertificateValidator());
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(rootCertificatePath: invalidPath),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Root CA file exists", output.ToString());
    }

    [Fact]
    public async Task Missing_root_ca_is_rejected_before_database_access()
    {
        using var variables = ConfigureProcess("Production", setRootCertificate: false);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Process Root CA setting", output.ToString());
    }

    [Fact]
    public async Task Unapproved_root_ca_is_rejected_before_database_access()
    {
        using var variables = ConfigureProcess("Production");
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations, rootIsApproved: false);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Official Supabase Root CA", output.ToString());
    }

    [Fact]
    public void Root_ca_validator_rejects_a_non_certificate_file()
    {
        var validator = new ApprovedSupabaseRootCertificateValidator();

        var inspection = validator.Inspect(typeof(InitialAccountsPreflightTests).Assembly.Location);

        Assert.Equal(RootCertificateInspectionStatus.InvalidCertificate, inspection.Status);
        Assert.True(inspection.FileExists);
        Assert.True(inspection.FileReadable);
        Assert.False(inspection.CertificateParsed);
    }

    [Fact]
    public void Root_ca_validator_distinguishes_thumbprint_mismatch()
    {
        using var certificate = CreateTemporaryCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        using var parsedCertificate = X509Certificate2.CreateFromPem(File.ReadAllText(certificate.Path));
        var inspection = new ApprovedSupabaseRootCertificateValidator().Inspect(certificate.Path);

        Assert.Equal(RootCertificateInspectionStatus.ThumbprintMismatch, inspection.Status);
        Assert.True(inspection.CertificateParsed);
        Assert.False(inspection.ThumbprintMatches);
        Assert.NotEmpty(inspection.Thumbprint!);
        Assert.Equal("CN=Preflight test CA", inspection.Subject);
        Assert.False(inspection.HasPrivateKey);
    }

    [Fact]
    public void Root_ca_validator_distinguishes_not_yet_valid_certificate()
    {
        using var certificate = CreateTemporaryCertificate(DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(30));
        var inspection = new ApprovedSupabaseRootCertificateValidator().Inspect(certificate.Path);

        Assert.Equal(RootCertificateInspectionStatus.NotYetValid, inspection.Status);
        Assert.True(inspection.NotYetValid);
        Assert.NotNull(inspection.NotBeforeUtc);
    }

    [Fact]
    public void Root_ca_validator_distinguishes_expired_certificate()
    {
        using var certificate = CreateTemporaryCertificate(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));
        var inspection = new ApprovedSupabaseRootCertificateValidator().Inspect(certificate.Path);

        Assert.Equal(RootCertificateInspectionStatus.Expired, inspection.Status);
        Assert.True(inspection.Expired);
        Assert.NotNull(inspection.NotAfterUtc);
    }

    [Fact]
    public async Task Duplicate_target_keywords_are_rejected_without_leaking_connection_string_values()
    {
        var duplicateConnectionString =
            $"Host={ApprovedHost};Host={ApprovedHost};Port=5432;Database=artgallery;SSL Mode=VerifyFull;Password=diagnostic-test-secret";
        using var variables = ConfigureProcess("Production", connectionStringOverride: duplicateConnectionString);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(connectionStringOverride: duplicateConnectionString),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Single-host connection string", output.ToString());
        Assert.DoesNotContain("diagnostic-test-secret", output.ToString());
        Assert.DoesNotContain(duplicateConnectionString, output.ToString());
    }

    [Fact]
    public async Task Trust_server_certificate_error_is_not_classified_as_a_root_ca_error()
    {
        const string testSecret = "diagnostic-test-secret";
        var connectionString = BuildConnectionString(ApprovedHost, 5432, "artgallery", "VerifyFull", true) +
            $";Password={testSecret}";
        using var variables = ConfigureProcess("Production", connectionStringOverride: connectionString);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(connectionStringOverride: connectionString),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Contains("FAIL|TrustServerCertificate|TrustServerCertificate is true", output.ToString());
        Assert.Contains("FAIL|Shared Npgsql configuration|TrustServerCertificate is enabled", output.ToString());
        Assert.DoesNotContain("Root CA configuration", output.ToString());
        Assert.DoesNotContain(testSecret, output.ToString());
        Assert.DoesNotContain(connectionString, output.ToString());
    }

    [Fact]
    public async Task Multiple_hosts_are_rejected_before_database_access()
    {
        const string multiHost = ApprovedHost + ",other.pooler.supabase.com";
        using var variables = ConfigureProcess("Production", host: multiHost);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(host: multiHost),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Single-host connection string", output.ToString());
    }

    [Fact]
    public async Task Duplicate_host_and_server_keywords_are_rejected()
    {
        var duplicateConnectionString =
            $"Host={ApprovedHost};Server=other.pooler.supabase.com;Port=5432;Database=artgallery;SSL Mode=VerifyFull;Trust Server Certificate=false";
        using var variables = ConfigureProcess("Production", connectionStringOverride: duplicateConnectionString);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(connectionStringOverride: duplicateConnectionString),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Single-host connection string", output.ToString());
    }

    [Fact]
    public async Task Hostname_diagnostics_do_not_leak_connection_credentials_or_malformed_values()
    {
        const string password = "preflight-private-password-value";
        const string malformedAllowedHost = "bad.host;Password=" + password;
        var connectionString = BuildConnectionString("wrong.pooler.supabase.com", 5432, "artgallery", "VerifyFull", false) +
            $";Username=private-user;Password={password}";
        using var variables = ConfigureProcess("Production", connectionStringOverride: connectionString, allowedHost: malformedAllowedHost);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(connectionStringOverride: connectionString, allowedHost: malformedAllowedHost),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("[suppressed: invalid hostname characters]", output.ToString());
        Assert.DoesNotContain(password, output.ToString());
        Assert.DoesNotContain("private-user", output.ToString());
        Assert.DoesNotContain(connectionString, output.ToString());
    }

    [Fact]
    public async Task Malformed_connection_string_reports_unavailable_host_without_leaking_input()
    {
        const string secret = "malformed-private-password";
        var malformedConnectionString =
            $"Host={ApprovedHost};Port=5432;Database=artgallery;SSL Mode=VerifyFull;Password={secret};InvalidSegment";
        using var variables = ConfigureProcess("Production", connectionStringOverride: malformedConnectionString);
        var operations = new RecordingPreflightOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(connectionStringOverride: malformedConnectionString),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("STATUS|Parsed connection hostname|Unavailable; connection string parsing failed.", output.ToString());
        Assert.Contains("SKIPPED|Connection hostname matches required hostname", output.ToString());
        Assert.DoesNotContain(secret, output.ToString());
        Assert.DoesNotContain(malformedConnectionString, output.ToString());
    }

    [Fact]
    public async Task Valid_configuration_uses_only_the_read_status_operation_and_reports_statuses()
    {
        using var variables = ConfigureProcess("Production");
        var provisioningSession = new ProvisioningSessionSentinel();
        var operations = new RecordingPreflightOperations
        {
            Result = new InitialAccountsPreflightDatabaseResult(
                true,
                true,
                false,
                false,
                false,
                false,
                true)
        };
        using var services = CreateServices(operations, provisioningSession: provisioningSession);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(0, exitCode);
        Assert.Equal(1, operations.ReadCount);
        Assert.NotNull(operations.Target);
        Assert.Equal(ApprovedHost, operations.Target.Host);
        Assert.Equal(5432, operations.Target.Port);
        Assert.Equal("artgallery", operations.Target.Database);
        Assert.Equal(0, provisioningSession.BeginCount);
        Assert.Contains("PASS|Client TLS certificate and hostname validation", output.ToString());
        Assert.Contains("PASS|Admin account absent", output.ToString());
        Assert.Contains("PASS|Customer account absent", output.ToString());
        Assert.Contains("STATUS|Admin role|Exists", output.ToString());
        Assert.Contains("STATUS|Root CA thumbprint|A4518A0933AF6949482CCA3014C007C369DF9F6F", output.ToString());
        Assert.Contains("STATUS|Root CA HasPrivateKey|false", output.ToString());
        Assert.Contains($"STATUS|Parsed connection hostname|{ApprovedHost}", output.ToString());
        Assert.Contains($"STATUS|Allowed hostname|{ApprovedHost}", output.ToString());
        Assert.Contains("PASS|Connection hostname matches required hostname", output.ToString());
        Assert.Contains("PASS|Allowed hostname matches required hostname", output.ToString());
        Assert.Contains("PASS|Connection hostname matches allowed hostname", output.ToString());
        Assert.DoesNotContain("Host=", output.ToString());
    }

    [Fact]
    public async Task Database_failure_is_reported_without_exposing_exception_details()
    {
        using var variables = ConfigureProcess("Production");
        var operations = new RecordingPreflightOperations
        {
            Failure = new InvalidOperationException("sensitive connection detail")
        };
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsPreflightCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(1, operations.ReadCount);
        Assert.Contains("InvalidOperationException", output.ToString());
        Assert.DoesNotContain("sensitive connection detail", output.ToString());
    }

    [Fact]
    public async Task Identity_status_reader_does_not_change_users_roles_or_memberships()
    {
        using var factory = new AuthorizationApiFactory(null, seedAuthorizationUsers: false);
        var userStore = factory.Services.GetRequiredService<InMemoryIdentityUserStore>();
        var roleStore = factory.Services.GetRequiredService<InMemoryIdentityRoleStore>();
        var admin = userStore.AddUser("admin@artgallery.local", "Test-only-Password-42!", "Admin");
        var customer = userStore.AddUser("usertest@artgallery.local", "Test-only-Password-42!", "Customer");
        roleStore.AddRole(new IdentityRole<Guid>("Admin") { NormalizedName = "ADMIN" });
        var adminHash = admin.PasswordHash;
        var customerHash = customer.PasswordHash;
        var usersBefore = userStore.CaptureSnapshot();
        var rolesBefore = roleStore.CaptureSnapshot();

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ArtGallery.Api.Entities.ApplicationUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var result = await InitialAccountsPreflightIdentityReader.ReadStatusAsync(userManager, roleManager);

        Assert.True(result.AdminExists);
        Assert.True(result.AdminHasAdminRole);
        Assert.True(result.CustomerExists);
        Assert.False(result.CustomerHasAdminRole);
        Assert.True(result.AdminRoleExists);
        Assert.Equal(adminHash, admin.PasswordHash);
        Assert.Equal(customerHash, customer.PasswordHash);

        var usersAfter = userStore.CaptureSnapshot();
        var rolesAfter = roleStore.CaptureSnapshot();
        Assert.Equal(usersBefore.UserIds.Order(), usersAfter.UserIds.Order());
        Assert.Equal(usersBefore.RolesByUser.Keys.Order(), usersAfter.RolesByUser.Keys.Order());
        foreach (var userId in usersBefore.RolesByUser.Keys)
        {
            Assert.Equal(usersBefore.RolesByUser[userId], usersAfter.RolesByUser[userId]);
        }
        Assert.Equal(rolesBefore.RoleIds.Order(), rolesAfter.RoleIds.Order());
        Assert.Equal(rolesBefore.ClaimsByRole.Keys.Order(), rolesAfter.ClaimsByRole.Keys.Order());
    }

    private static ServiceProvider CreateServices(
        RecordingPreflightOperations operations,
        bool rootIsApproved = true,
        ProvisioningSessionSentinel? provisioningSession = null,
        IApprovedSupabaseRootCertificateValidator? rootValidator = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IInitialAccountsPreflightOperations>(operations);
        services.AddSingleton<IApprovedSupabaseRootCertificateValidator>(
            rootValidator ?? new FixedRootCertificateValidator(rootIsApproved));
        if (provisioningSession is not null)
        {
            services.AddSingleton<IProvisioningDatabaseSession>(provisioningSession);
        }

        return services.BuildServiceProvider();
    }

    private static IConfiguration CreateConfiguration(
        string host = ApprovedHost,
        int port = 5432,
        string database = "artgallery",
        string sslMode = "VerifyFull",
        bool trustServerCertificate = false,
        string? rootCertificatePath = null,
        string allowedHost = ApprovedHost,
        string? connectionStringOverride = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionStringOverride ??
                BuildConnectionString(host, port, database, sslMode, trustServerCertificate),
            ["Database:RootCertificate"] = rootCertificatePath ?? RootCertificatePath,
            ["Provisioning:AllowedDatabaseHost"] = allowedHost
        };
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static string RootCertificatePath => typeof(InitialAccountsPreflightTests).Assembly.Location;

    private static string BuildConnectionString(
        string host,
        int port,
        string database,
        string sslMode,
        bool trustServerCertificate,
        bool includeTrustSetting = true)
    {
        var trustSetting = includeTrustSetting
            ? $";Trust Server Certificate={trustServerCertificate.ToString().ToLowerInvariant()}"
            : string.Empty;
        return $"Host={host};Port={port};Database={database};SSL Mode={sslMode}{trustSetting}";
    }

    private static ProcessEnvironmentScope ConfigureProcess(
        string? aspNetEnvironment,
        string host = ApprovedHost,
        int port = 5432,
        string database = "artgallery",
        string sslMode = "VerifyFull",
        bool trustServerCertificate = false,
        bool setConnection = true,
        bool setRootCertificate = true,
        bool setAllowedHost = true,
        string? rootCertificatePath = null,
        string allowedHost = ApprovedHost,
        string? connectionStringOverride = null)
    {
        var scope = new ProcessEnvironmentScope();
        scope.Set(EnvironmentKey, aspNetEnvironment);
        scope.Set(ConnectionStringKey, setConnection
            ? connectionStringOverride ?? BuildConnectionString(host, port, database, sslMode, trustServerCertificate)
            : null);
        scope.Set(RootPath, setRootCertificate ? rootCertificatePath ?? RootCertificatePath : null);
        scope.Set(AllowedHostKey, setAllowedHost ? allowedHost : null);
        return scope;
    }

    private static IHostEnvironment CreateEnvironment(string environmentName) => new TestHostEnvironment
    {
        EnvironmentName = environmentName,
        ApplicationName = typeof(InitialAccountsPreflightTests).Assembly.GetName().Name!,
        ContentRootPath = AppContext.BaseDirectory,
        ContentRootFileProvider = new NullFileProvider()
    };

    private static IConfiguration CreateBuilderConfiguration(string connectionString) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Database:RootCertificate"] = RootCertificatePath
            })
            .Build();

    private static TemporaryCertificate CreateTemporaryCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        var path = Path.Combine(Path.GetTempPath(), $"preflight-root-{Guid.NewGuid():N}.pem");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Preflight test CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(notBefore, notAfter);
        File.WriteAllText(path, certificate.ExportCertificatePem());
        return new TemporaryCertificate(path);
    }

    private sealed class RecordingPreflightOperations : IInitialAccountsPreflightOperations
    {
        public int ReadCount { get; private set; }
        public ProvisioningDatabaseTarget? Target { get; private set; }
        public Exception? Failure { get; init; }
        public InitialAccountsPreflightDatabaseResult Result { get; init; } = new(true, true, false, false, false, false, false);

        public Task<InitialAccountsPreflightDatabaseResult> ReadStatusAsync(ProvisioningDatabaseTarget target)
        {
            ReadCount++;
            Target = target;
            if (Failure is not null)
            {
                throw Failure;
            }

            return Task.FromResult(Result);
        }
    }

    private sealed class FixedRootCertificateValidator(bool isApproved) : IApprovedSupabaseRootCertificateValidator
    {
        public RootCertificateInspection Inspect(string? path)
        {
            var now = DateTime.UtcNow;
            return new RootCertificateInspection(
                isApproved ? RootCertificateInspectionStatus.Approved : RootCertificateInspectionStatus.ThumbprintMismatch,
                true,
                true,
                isApproved ? "A4518A0933AF6949482CCA3014C007C369DF9F6F" : "0000000000000000000000000000000000000000",
                "CN=Approved test CA",
                now.AddYears(-1),
                now.AddYears(1),
                false,
                isApproved,
                false,
                false);
        }
    }

    private sealed class TemporaryCertificate(string path) : IDisposable
    {
        public string Path => path;

        public void Dispose() => File.Delete(path);
    }

    private sealed class ProvisioningSessionSentinel : IProvisioningDatabaseSession
    {
        public int BeginCount { get; private set; }

        public Task<IProvisioningTransaction> BeginAsync(ProvisioningDatabaseTarget target)
        {
            BeginCount++;
            throw new InvalidOperationException("The read-only preflight must not start a provisioning transaction.");
        }
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = string.Empty;
        public string ApplicationName { get; set; } = string.Empty;
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class ProcessEnvironmentScope : IDisposable
    {
        private static readonly string[] Names = [EnvironmentKey, ConnectionStringKey, RootPath, AllowedHostKey];
        private readonly Dictionary<string, string?> _originalValues = Names.ToDictionary(
            name => name,
            name => Environment.GetEnvironmentVariable(name));

        public void Set(string name, string? value) => Environment.SetEnvironmentVariable(name, value);

        public void Dispose()
        {
            foreach (var pair in _originalValues)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
    }
}
