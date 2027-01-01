using ArtGallery.Api.Provisioning;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class InitialAccountsVerificationTests
{
    private const string ApprovedHost = "aws-1-ap-northeast-1.pooler.supabase.com";
    private const string ConnectionStringKey = "ConnectionStrings__DefaultConnection";
    private const string RootCertificateKey = "Database__RootCertificate";
    private const string AllowedHostKey = "Provisioning__AllowedDatabaseHost";
    private const string EnvironmentKey = "ASPNETCORE_ENVIRONMENT";

    [Fact]
    public async Task Non_production_environment_is_rejected_before_database_access()
    {
        using var variables = ConfigureProcess(environment: "Development");
        var operations = new RecordingVerificationOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsVerificationCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Development"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Production environment", output.ToString());
        Assert.Contains("OVERALL|FAIL", output.ToString());
    }

    [Fact]
    public async Task Missing_process_configuration_is_rejected_before_database_access()
    {
        using var variables = ConfigureProcess(setConnectionString: false, setRootCertificate: false, setAllowedHost: false);
        var operations = new RecordingVerificationOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsVerificationCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Process connection string", output.ToString());
        Assert.Contains("FAIL|Process Root CA setting", output.ToString());
        Assert.Contains("FAIL|Process approved-host setting", output.ToString());
        Assert.Contains("SKIPPED|Connected endpoint and account verification", output.ToString());
    }

    [Theory]
    [InlineData("wrong.pooler.supabase.com", 5432, "artgallery", "VerifyFull", false)]
    [InlineData(ApprovedHost, 6543, "artgallery", "VerifyFull", false)]
    [InlineData(ApprovedHost, 5432, "wrong_database", "VerifyFull", false)]
    [InlineData(ApprovedHost, 5432, "artgallery", "Require", false)]
    [InlineData(ApprovedHost, 5432, "artgallery", "VerifyFull", true)]
    public async Task Invalid_endpoint_or_tls_is_rejected_before_database_access(
        string host,
        int port,
        string database,
        string sslMode,
        bool trustServerCertificate)
    {
        using var variables = ConfigureProcess(host, port, database, sslMode, trustServerCertificate);
        var operations = new RecordingVerificationOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsVerificationCommand.RunAsync(
            services,
            CreateConfiguration(host, port, database, sslMode, trustServerCertificate),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("OVERALL|FAIL", output.ToString());
        Assert.Contains("SKIPPED|Connected endpoint and account verification", output.ToString());
    }

    [Fact]
    public async Task Incorrect_allowed_host_is_rejected_before_database_access()
    {
        const string unexpectedHost = "other.pooler.supabase.com";
        using var variables = ConfigureProcess(allowedHost: unexpectedHost);
        var operations = new RecordingVerificationOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsVerificationCommand.RunAsync(
            services,
            CreateConfiguration(allowedHost: unexpectedHost),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Approved database host", output.ToString());
    }

    [Fact]
    public async Task Duplicate_and_multi_host_targets_are_rejected_before_database_access()
    {
        var duplicate = $"Host={ApprovedHost};Server=other.pooler.supabase.com;Port=5432;Database=artgallery;SSL Mode=VerifyFull;Trust Server Certificate=false";
        using var variables = ConfigureProcess(connectionString: duplicate);
        var operations = new RecordingVerificationOperations();
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsVerificationCommand.RunAsync(
            services,
            CreateConfiguration(connectionString: duplicate),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Single-host connection string", output.ToString());

        var multiHost = $"Host={ApprovedHost},other.pooler.supabase.com;Port=5432;Database=artgallery;SSL Mode=VerifyFull;Trust Server Certificate=false";
        using var multiHostVariables = ConfigureProcess(connectionString: multiHost);
        var multiHostOperations = new RecordingVerificationOperations();
        using var multiHostServices = CreateServices(multiHostOperations);
        var multiHostOutput = new StringWriter();

        exitCode = await InitialAccountsVerificationCommand.RunAsync(
            multiHostServices,
            CreateConfiguration(connectionString: multiHost),
            CreateEnvironment("Production"),
            multiHostOutput);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, multiHostOperations.ReadCount);
        Assert.Contains("FAIL|Single-host connection string", multiHostOutput.ToString());
    }

    [Fact]
    public async Task Unapproved_root_ca_is_rejected_before_database_access()
    {
        using var variables = ConfigureProcess();
        var operations = new RecordingVerificationOperations();
        using var services = CreateServices(operations, rootCertificateApproved: false);
        var output = new StringWriter();

        var exitCode = await InitialAccountsVerificationCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, operations.ReadCount);
        Assert.Contains("FAIL|Official Root CA and certificate validity", output.ToString());
    }

    [Fact]
    public async Task Valid_accounts_and_memberships_return_overall_pass_without_provisioning()
    {
        const string testPassword = "verification-test-only-password";
        const string testUsername = "verification-test-only-user";
        var connectionString = BuildConnectionString(ApprovedHost, 5432, "artgallery", "VerifyFull", false) +
            $";Username={testUsername};Password={testPassword}";
        using var variables = ConfigureProcess(connectionString: connectionString);
        var operations = new RecordingVerificationOperations
        {
            Result = new InitialAccountsVerificationDatabaseResult(true, 1, 1, 1, true, false)
        };
        var provisioningSession = new ProvisioningSessionSentinel();
        using var services = CreateServices(operations, provisioningSession: provisioningSession);
        var output = new StringWriter();

        var exitCode = await InitialAccountsVerificationCommand.RunAsync(
            services,
            CreateConfiguration(connectionString: connectionString),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(0, exitCode);
        Assert.Equal(1, operations.ReadCount);
        Assert.Equal(ApprovedHost, operations.Target!.Host);
        Assert.Equal(5432, operations.Target.Port);
        Assert.Equal("artgallery", operations.Target.Database);
        Assert.Equal(0, provisioningSession.BeginCount);
        Assert.Contains("PASS|Admin account exists exactly once", output.ToString());
        Assert.Contains("PASS|Customer account exists exactly once", output.ToString());
        Assert.Contains("PASS|Admin role exists exactly once", output.ToString());
        Assert.Contains("PASS|Admin has Admin membership", output.ToString());
        Assert.Contains("PASS|Customer does not have Admin membership", output.ToString());
        Assert.EndsWith("OVERALL|PASS" + Environment.NewLine, output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(testPassword, output.ToString());
        Assert.DoesNotContain(testUsername, output.ToString());
        Assert.DoesNotContain(connectionString, output.ToString());
    }

    [Theory]
    [InlineData(0, 1, 1, false, false)]
    [InlineData(1, 0, 1, false, false)]
    [InlineData(1, 1, 0, false, false)]
    [InlineData(2, 1, 1, true, false)]
    [InlineData(1, 2, 1, true, false)]
    [InlineData(1, 1, 2, true, false)]
    [InlineData(1, 1, 1, false, false)]
    [InlineData(1, 1, 1, true, true)]
    public async Task Any_duplicate_or_incorrect_identity_state_returns_overall_fail(
        int adminCount,
        int customerCount,
        int roleCount,
        bool adminHasRole,
        bool customerHasRole)
    {
        using var variables = ConfigureProcess();
        var operations = new RecordingVerificationOperations
        {
            Result = new InitialAccountsVerificationDatabaseResult(
                true,
                adminCount,
                customerCount,
                roleCount,
                adminHasRole,
                customerHasRole)
        };
        using var services = CreateServices(operations);
        var output = new StringWriter();

        var exitCode = await InitialAccountsVerificationCommand.RunAsync(
            services,
            CreateConfiguration(),
            CreateEnvironment("Production"),
            output);

        Assert.Equal(1, exitCode);
        Assert.Equal(1, operations.ReadCount);
        Assert.EndsWith("OVERALL|FAIL" + Environment.NewLine, output.ToString(), StringComparison.Ordinal);
    }

    private static ServiceProvider CreateServices(
        RecordingVerificationOperations operations,
        bool rootCertificateApproved = true,
        ProvisioningSessionSentinel? provisioningSession = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IInitialAccountsVerificationOperations>(operations);
        services.AddSingleton<IApprovedSupabaseRootCertificateValidator>(new FixedRootCertificateValidator(rootCertificateApproved));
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
        string allowedHost = ApprovedHost,
        string? connectionString = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString ?? BuildConnectionString(host, port, database, sslMode, trustServerCertificate),
            ["Database:RootCertificate"] = RootCertificatePath,
            ["Provisioning:AllowedDatabaseHost"] = allowedHost
        };
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static string BuildConnectionString(string host, int port, string database, string sslMode, bool trustServerCertificate) =>
        $"Host={host};Port={port};Database={database};SSL Mode={sslMode};Trust Server Certificate={trustServerCertificate.ToString().ToLowerInvariant()}";

    private static string RootCertificatePath => typeof(InitialAccountsVerificationTests).Assembly.Location;

    private static ProcessEnvironmentScope ConfigureProcess(
        string host = ApprovedHost,
        int port = 5432,
        string database = "artgallery",
        string sslMode = "VerifyFull",
        bool trustServerCertificate = false,
        bool setConnectionString = true,
        bool setRootCertificate = true,
        bool setAllowedHost = true,
        string allowedHost = ApprovedHost,
        string? connectionString = null,
        string environment = "Production")
    {
        var scope = new ProcessEnvironmentScope();
        scope.Set(EnvironmentKey, environment);
        scope.Set(ConnectionStringKey, setConnectionString
            ? connectionString ?? BuildConnectionString(host, port, database, sslMode, trustServerCertificate)
            : null);
        scope.Set(RootCertificateKey, setRootCertificate ? RootCertificatePath : null);
        scope.Set(AllowedHostKey, setAllowedHost ? allowedHost : null);
        return scope;
    }

    private static IHostEnvironment CreateEnvironment(string environmentName) => new TestHostEnvironment
    {
        EnvironmentName = environmentName,
        ApplicationName = typeof(InitialAccountsVerificationTests).Assembly.GetName().Name!,
        ContentRootPath = AppContext.BaseDirectory,
        ContentRootFileProvider = new NullFileProvider()
    };

    private sealed class RecordingVerificationOperations : IInitialAccountsVerificationOperations
    {
        public int ReadCount { get; private set; }
        public ProvisioningDatabaseTarget? Target { get; private set; }
        public InitialAccountsVerificationDatabaseResult Result { get; init; } = new(true, 1, 1, 1, true, false);

        public Task<InitialAccountsVerificationDatabaseResult> VerifyReadOnlyAsync(ProvisioningDatabaseTarget target)
        {
            ReadCount++;
            Target = target;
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
                isApproved ? InitialAccountsPreflightCommand.ApprovedRootThumbprint : "0000000000000000000000000000000000000000",
                "CN=Verification test CA",
                now.AddYears(-1),
                now.AddYears(1),
                false,
                isApproved,
                false,
                false);
        }
    }

    private sealed class ProvisioningSessionSentinel : IProvisioningDatabaseSession
    {
        public int BeginCount { get; private set; }

        public Task<IProvisioningTransaction> BeginAsync(ProvisioningDatabaseTarget target)
        {
            BeginCount++;
            throw new InvalidOperationException("Verification must not start a provisioning transaction.");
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
        private static readonly string[] Names = [EnvironmentKey, ConnectionStringKey, RootCertificateKey, AllowedHostKey];
        private readonly Dictionary<string, string?> _originalValues = Names.ToDictionary(
            name => name,
            Environment.GetEnvironmentVariable);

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