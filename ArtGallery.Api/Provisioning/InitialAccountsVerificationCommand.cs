using System.Data.Common;
using System.Security.Authentication;
using System.Security.Cryptography;
using ArtGallery.Api.Data;
using ArtGallery.Api.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace ArtGallery.Api.Provisioning;

internal static class InitialAccountsVerificationCommand
{
    private const string ApprovedHost = "aws-1-ap-northeast-1.pooler.supabase.com";
    private const int ApprovedPort = 5432;
    private const string ApprovedDatabase = "artgallery";

    public static async Task<int> RunAsync(
        IServiceProvider services,
        IConfiguration configuration,
        IHostEnvironment environment,
        TextWriter output)
    {
        var checks = new List<VerificationCheck>();
        var processEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var processConnectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        var processRootCertificate = Environment.GetEnvironmentVariable("Database__RootCertificate");
        var processAllowedHost = Environment.GetEnvironmentVariable("Provisioning__AllowedDatabaseHost");
        var isProduction = string.Equals(environment.EnvironmentName, Environments.Production, StringComparison.Ordinal) &&
            string.Equals(processEnvironment, Environments.Production, StringComparison.Ordinal);

        AddCheck(checks, "Production environment", isProduction,
            isProduction ? "The host and process environments are Production." : "Both environments must be Production.");
        AddCheck(checks, "Process connection string", !string.IsNullOrWhiteSpace(processConnectionString),
            !string.IsNullOrWhiteSpace(processConnectionString) ? "Present." : "ConnectionStrings__DefaultConnection is required.");
        AddCheck(checks, "Process Root CA setting", !string.IsNullOrWhiteSpace(processRootCertificate),
            !string.IsNullOrWhiteSpace(processRootCertificate) ? "Present." : "Database__RootCertificate is required.");
        AddCheck(checks, "Process approved-host setting", !string.IsNullOrWhiteSpace(processAllowedHost),
            !string.IsNullOrWhiteSpace(processAllowedHost) ? "Present." : "Provisioning__AllowedDatabaseHost is required.");

        if (!isProduction || string.IsNullOrWhiteSpace(processConnectionString) ||
            string.IsNullOrWhiteSpace(processRootCertificate) || string.IsNullOrWhiteSpace(processAllowedHost))
        {
            AddSkipped(checks, "Effective configuration and target validation", "Required Production process configuration is incomplete.");
            AddSkipped(checks, "Connected endpoint and account verification", "Configuration validation failed; no database connection was attempted.");
            return await WriteReportAsync(output, checks);
        }

        var effectiveConnectionString = configuration.GetConnectionString("DefaultConnection");
        var effectiveRootCertificate = configuration["Database:RootCertificate"];
        var effectiveAllowedHost = configuration["Provisioning:AllowedDatabaseHost"];
        var sourcesMatch =
            string.Equals(effectiveConnectionString, processConnectionString, StringComparison.Ordinal) &&
            string.Equals(effectiveRootCertificate, processRootCertificate, StringComparison.Ordinal) &&
            string.Equals(effectiveAllowedHost, processAllowedHost, StringComparison.Ordinal);
        AddCheck(checks, "Effective Production configuration source", sourcesMatch,
            sourcesMatch ? "Effective values match the required process-level settings." : "Effective settings do not match the required process-level values.");

        if (!sourcesMatch)
        {
            AddSkipped(checks, "Effective configuration and target validation", "Configuration source validation failed.");
            AddSkipped(checks, "Connected endpoint and account verification", "Configuration validation failed; no database connection was attempted.");
            return await WriteReportAsync(output, checks);
        }

        NpgsqlConnectionStringBuilder suppliedBuilder;
        try
        {
            suppliedBuilder = new NpgsqlConnectionStringBuilder(processConnectionString);
        }
        catch (ArgumentException)
        {
            AddCheck(checks, "Connection string syntax", false, "The connection string could not be parsed; its contents are suppressed.");
            AddSkipped(checks, "Official Root CA", "Connection string parsing failed.");
            AddSkipped(checks, "Shared Npgsql configuration", "Connection string parsing failed.");
            AddSkipped(checks, "Connected endpoint and account verification", "Configuration validation failed; no database connection was attempted.");
            return await WriteReportAsync(output, checks);
        }

        var suppliedHost = suppliedBuilder.Host ?? string.Empty;
        var hostMatches = string.Equals(suppliedHost, ApprovedHost, StringComparison.OrdinalIgnoreCase);
        var allowedHostMatches = string.Equals(effectiveAllowedHost, ApprovedHost, StringComparison.OrdinalIgnoreCase);
        var hostWhitespace = ProvisioningDatabaseTarget.HasLeadingOrTrailingWhitespaceInConnectionStringValue(
            processConnectionString,
            "Host", "Server", "Data Source", "Address", "Addr", "Network Address");
        var allowedHostWhitespace = !string.IsNullOrEmpty(effectiveAllowedHost) &&
            (char.IsWhiteSpace(effectiveAllowedHost[0]) || char.IsWhiteSpace(effectiveAllowedHost[^1]));
        var singleUnambiguousHost = !suppliedHost.Contains(',') &&
            !ProvisioningDatabaseTarget.IsAmbiguousConnectionString(processConnectionString);

        AddCheck(checks, "Approved database host", hostMatches && allowedHostMatches && !hostWhitespace && !allowedHostWhitespace,
            hostMatches && allowedHostMatches && !hostWhitespace && !allowedHostWhitespace
                ? "The connection and allowed host match the approved hostname."
                : "The connection and allowed host must match the approved hostname without surrounding whitespace.");
        AddCheck(checks, "Single-host connection string", singleUnambiguousHost,
            singleUnambiguousHost ? "One unambiguous database target is configured." : "Multiple hosts or ambiguous target keywords are not allowed.");
        AddCheck(checks, "Approved database port", suppliedBuilder.Port == ApprovedPort,
            suppliedBuilder.Port == ApprovedPort ? "Port 5432 is configured." : "Port must be 5432.");
        AddCheck(checks, "Approved database name", string.Equals(suppliedBuilder.Database, ApprovedDatabase, StringComparison.Ordinal),
            string.Equals(suppliedBuilder.Database, ApprovedDatabase, StringComparison.Ordinal) ? "Database artgallery is configured." : "Database must be artgallery.");
        AddCheck(checks, "VerifyFull TLS mode", suppliedBuilder.SslMode == SslMode.VerifyFull,
            suppliedBuilder.SslMode == SslMode.VerifyFull ? "SSL Mode is VerifyFull." : "SSL Mode must be VerifyFull.");
        AddCheck(checks, "TrustServerCertificate", !DatabaseConnectionConfiguration.TrustServerCertificateEnabled(suppliedBuilder),
            DatabaseConnectionConfiguration.TrustServerCertificateEnabled(suppliedBuilder)
                ? "TrustServerCertificate is enabled and is rejected."
                : "Certificate trust bypass is disabled.");
        AddCheck(checks, "Centralized Root CA", string.IsNullOrWhiteSpace(suppliedBuilder.RootCertificate),
            string.IsNullOrWhiteSpace(suppliedBuilder.RootCertificate)
                ? "The Root CA is supplied only through Database:RootCertificate."
                : "Remove the inline Root Certificate keyword.");

        var rootValidator = services.GetRequiredService<IApprovedSupabaseRootCertificateValidator>();
        var rootInspection = rootValidator.Inspect(effectiveRootCertificate);
        AddCheck(checks, "Official Root CA and certificate validity", rootInspection.IsApproved,
            rootInspection.IsApproved
                ? "The configured certificate is the approved, currently valid Supabase Root CA."
                : $"The configured Root CA failed validation ({rootInspection.Status}); certificate details are suppressed.");

        NpgsqlConnectionStringBuilder? effectiveBuilder = null;
        try
        {
            effectiveBuilder = DatabaseConnectionConfiguration.CreateBuilder(configuration);
        }
        catch (InvalidOperationException)
        {
            AddCheck(checks, "Shared Npgsql configuration", false, "The shared application builder rejected the settings; values are suppressed.");
        }
        catch (ArgumentException)
        {
            AddCheck(checks, "Shared Npgsql configuration", false, "The shared application builder rejected the settings; values are suppressed.");
        }

        if (effectiveBuilder is not null)
        {
            AddCheck(checks, "Shared Npgsql configuration", true, "The shared application builder accepted the effective settings.");
            var targetMatches = string.Equals(effectiveBuilder.Host, ApprovedHost, StringComparison.OrdinalIgnoreCase) &&
                effectiveBuilder.Port == ApprovedPort &&
                string.Equals(effectiveBuilder.Database, ApprovedDatabase, StringComparison.Ordinal) &&
                effectiveBuilder.SslMode == SslMode.VerifyFull &&
                !DatabaseConnectionConfiguration.TrustServerCertificateEnabled(effectiveBuilder) &&
                string.Equals(effectiveBuilder.RootCertificate, effectiveRootCertificate, StringComparison.Ordinal);
            AddCheck(checks, "Effective shared target and TLS policy", targetMatches,
                targetMatches ? "The shared builder enforces the approved endpoint, VerifyFull, and configured Root CA." : "The shared builder target or TLS policy does not match the approved settings.");
        }
        else
        {
            AddSkipped(checks, "Effective shared target and TLS policy", "The shared Npgsql builder rejected the configuration.");
        }

        if (checks.Any(check => check.State == "FAIL"))
        {
            AddSkipped(checks, "Connected endpoint and account verification", "Configuration validation failed; no database connection was attempted.");
            return await WriteReportAsync(output, checks);
        }

        var target = new ProvisioningDatabaseTarget(ApprovedHost, ApprovedPort, ApprovedDatabase, SslMode.VerifyFull, effectiveBuilder!.RootCertificate);
        InitialAccountsVerificationDatabaseResult databaseResult;
        try
        {
            using var scope = services.CreateScope();
            var operations = scope.ServiceProvider.GetRequiredService<IInitialAccountsVerificationOperations>();
            databaseResult = await operations.VerifyReadOnlyAsync(target);
        }
        catch (Exception exception) when (exception is NpgsqlException or DbException or InvalidOperationException or
            TimeoutException or IOException or AuthenticationException or CryptographicException or ArgumentException or
            FormatException or UnauthorizedAccessException or OperationCanceledException)
        {
            AddCheck(checks, "Connected endpoint and account verification", false,
                $"Read-only verification failed ({exception.GetType().Name}); exception details are suppressed.");
            return await WriteReportAsync(output, checks);
        }

        AddCheck(checks, "Connected endpoint and database identity", databaseResult.EndpointMatches,
            databaseResult.EndpointMatches
                ? "The opened connection host, port, and database identity match the approved target."
                : "The opened connection host, port, or database identity did not match the approved target.");

        if (!databaseResult.EndpointMatches)
        {
            AddSkipped(checks, "Initial account and role state", "Identity queries were not run because the connected target did not match.");
            return await WriteReportAsync(output, checks);
        }

        AddCheck(checks, "Admin account exists exactly once", databaseResult.AdminAccountCount == 1,
            $"Matching Admin account count: {FormatCount(databaseResult.AdminAccountCount)}; exactly one is required.");
        AddCheck(checks, "Customer account exists exactly once", databaseResult.CustomerAccountCount == 1,
            $"Matching Customer account count: {FormatCount(databaseResult.CustomerAccountCount)}; exactly one is required.");
        AddCheck(checks, "Admin role exists exactly once", databaseResult.AdminRoleCount == 1,
            $"Matching Admin role count: {FormatCount(databaseResult.AdminRoleCount)}; exactly one is required.");
        var adminMembershipIsValid = databaseResult.AdminAccountCount == 1 &&
            databaseResult.AdminRoleCount == 1 && databaseResult.AdminHasAdminRole == true;
        AddCheck(checks, "Admin has Admin membership", adminMembershipIsValid,
            adminMembershipIsValid
                ? "The unique Admin account has Admin membership."
                : "The Admin account and role must each exist exactly once, and the account must have Admin membership.");
        var customerMembershipIsValid = databaseResult.CustomerAccountCount == 1 &&
            databaseResult.CustomerHasAdminRole == false;
        AddCheck(checks, "Customer does not have Admin membership", customerMembershipIsValid,
            customerMembershipIsValid
                ? "The unique Customer account does not have Admin membership."
                : "The Customer account must exist exactly once and must not have Admin membership.");

        return await WriteReportAsync(output, checks);
    }

    private static string FormatCount(int? count) => count?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unavailable";

    private static void AddCheck(List<VerificationCheck> checks, string name, bool passed, string detail) =>
        checks.Add(new VerificationCheck(passed ? "PASS" : "FAIL", name, detail));

    private static void AddSkipped(List<VerificationCheck> checks, string name, string detail) =>
        checks.Add(new VerificationCheck("SKIPPED", name, detail));

    private static async Task<int> WriteReportAsync(TextWriter output, IReadOnlyCollection<VerificationCheck> checks)
    {
        foreach (var check in checks)
        {
            await output.WriteLineAsync($"{check.State}|{check.Name}|{check.Detail}");
        }

        var passed = checks.All(check => check.State == "PASS");
        await output.WriteLineAsync(passed ? "OVERALL|PASS" : "OVERALL|FAIL");
        return passed ? 0 : 1;
    }

    private sealed record VerificationCheck(string State, string Name, string Detail);
}

internal interface IInitialAccountsVerificationOperations
{
    Task<InitialAccountsVerificationDatabaseResult> VerifyReadOnlyAsync(ProvisioningDatabaseTarget target);
}

internal sealed record InitialAccountsVerificationDatabaseResult(
    bool EndpointMatches,
    int? AdminAccountCount,
    int? CustomerAccountCount,
    int? AdminRoleCount,
    bool? AdminHasAdminRole,
    bool? CustomerHasAdminRole);

internal sealed class EfInitialAccountsVerificationOperations(
    AppDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager) : IInitialAccountsVerificationOperations
{
    private const string AdminEmail = "admin@artgallery.local";
    private const string CustomerEmail = "usertest@artgallery.local";
    private const string AdminRoleName = "Admin";

    public async Task<InitialAccountsVerificationDatabaseResult> VerifyReadOnlyAsync(ProvisioningDatabaseTarget target)
    {
        if (dbContext.Database.GetDbConnection() is not NpgsqlConnection connection)
        {
            throw new InvalidOperationException("The configured database connection is not Npgsql.");
        }

        var activeBuilder = new NpgsqlConnectionStringBuilder(connection.ConnectionString);
        if (!target.Matches(activeBuilder))
        {
            throw new InvalidOperationException("The active database target did not match the validated target.");
        }

        var opened = false;
        try
        {
            await dbContext.Database.OpenConnectionAsync();
            opened = true;

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT current_database()";
            var databaseValue = await command.ExecuteScalarAsync();
            var endpointMatches =
                string.Equals(connection.Host, target.Host, StringComparison.OrdinalIgnoreCase) &&
                connection.Port == target.Port &&
                databaseValue is string connectedDatabase &&
                string.Equals(connectedDatabase, target.Database, StringComparison.Ordinal);

            if (!endpointMatches)
            {
                return new InitialAccountsVerificationDatabaseResult(false, null, null, null, null, null);
            }

            var normalizedAdminEmail = userManager.NormalizeEmail(AdminEmail);
            var normalizedCustomerEmail = userManager.NormalizeEmail(CustomerEmail);
            var normalizedAdminRole = roleManager.NormalizeKey(AdminRoleName);
            if (string.IsNullOrWhiteSpace(normalizedAdminEmail) ||
                string.IsNullOrWhiteSpace(normalizedCustomerEmail) ||
                string.IsNullOrWhiteSpace(normalizedAdminRole))
            {
                throw new InvalidOperationException("Identity normalization did not produce the required lookup keys.");
            }

            var adminUserIds = await dbContext.Users.AsNoTracking()
                .Where(user => user.NormalizedEmail == normalizedAdminEmail)
                .Select(user => user.Id)
                .ToListAsync();
            var customerUserIds = await dbContext.Users.AsNoTracking()
                .Where(user => user.NormalizedEmail == normalizedCustomerEmail)
                .Select(user => user.Id)
                .ToListAsync();
            var adminRoleCount = await dbContext.Roles.AsNoTracking()
                .CountAsync(role => role.NormalizedName == normalizedAdminRole);

            bool? adminHasAdminRole = null;
            if (adminUserIds.Count == 1 && adminRoleCount == 1)
            {
                adminHasAdminRole = await userManager.IsInRoleAsync(new ApplicationUser { Id = adminUserIds[0] }, AdminRoleName);
            }

            bool? customerHasAdminRole = null;
            if (customerUserIds.Count == 1 && adminRoleCount == 1)
            {
                customerHasAdminRole = await userManager.IsInRoleAsync(new ApplicationUser { Id = customerUserIds[0] }, AdminRoleName);
            }

            return new InitialAccountsVerificationDatabaseResult(
                true,
                adminUserIds.Count,
                customerUserIds.Count,
                adminRoleCount,
                adminHasAdminRole,
                customerHasAdminRole);
        }
        finally
        {
            if (opened && dbContext.Database.GetDbConnection().State != System.Data.ConnectionState.Closed)
            {
                await dbContext.Database.CloseConnectionAsync();
            }
        }
    }
}