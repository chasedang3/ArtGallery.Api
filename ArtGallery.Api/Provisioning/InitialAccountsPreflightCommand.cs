using System.Data.Common;
using System.Globalization;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ArtGallery.Api.Data;
using ArtGallery.Api.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace ArtGallery.Api.Provisioning;

internal static class InitialAccountsPreflightCommand
{
    private const string ApprovedHost = "aws-1-ap-northeast-1.pooler.supabase.com";
    private const int ApprovedPort = 5432;
    private const string ApprovedDatabase = "artgallery";
    internal const string ApprovedRootThumbprint = "A4518A0933AF6949482CCA3014C007C369DF9F6F";
    private const string AdminEmail = "admin@artgallery.local";
    private const string CustomerEmail = "usertest@artgallery.local";
    private const string AdminRoleName = "Admin";

    public static async Task<int> RunAsync(
        IServiceProvider services,
        IConfiguration configuration,
        IHostEnvironment environment,
        TextWriter output)
    {
        var checks = new List<PreflightCheck>();
        var processEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var processConnectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        var processRootCertificate = Environment.GetEnvironmentVariable("Database__RootCertificate");
        var processAllowedHost = Environment.GetEnvironmentVariable("Provisioning__AllowedDatabaseHost");
        var environmentIsProduction = string.Equals(environment.EnvironmentName, Environments.Production, StringComparison.Ordinal) &&
            string.Equals(processEnvironment, Environments.Production, StringComparison.Ordinal);

        AddCheck(checks, "Production environment", environmentIsProduction,
            environmentIsProduction
                ? "The effective host environment and ASPNETCORE_ENVIRONMENT are Production."
                : "Both the effective host environment and ASPNETCORE_ENVIRONMENT must be Production.");
        AddCheck(checks, "Process connection string", !string.IsNullOrWhiteSpace(processConnectionString),
            !string.IsNullOrWhiteSpace(processConnectionString)
                ? "The required process-level setting is present."
                : "ConnectionStrings__DefaultConnection is required.");
        AddCheck(checks, "Process Root CA setting", !string.IsNullOrWhiteSpace(processRootCertificate),
            !string.IsNullOrWhiteSpace(processRootCertificate)
                ? "The required process-level setting is present."
                : "Database__RootCertificate is required.");
        AddCheck(checks, "Process approved-host setting", !string.IsNullOrWhiteSpace(processAllowedHost),
            !string.IsNullOrWhiteSpace(processAllowedHost)
                ? "The required process-level setting is present."
                : "Provisioning__AllowedDatabaseHost is required.");

        if (!environmentIsProduction ||
            string.IsNullOrWhiteSpace(processConnectionString) ||
            string.IsNullOrWhiteSpace(processRootCertificate) ||
            string.IsNullOrWhiteSpace(processAllowedHost))
        {
            AddSkipped(checks, "Effective connection settings", "Required Production process configuration is incomplete.");
            AddSkipped(checks, "Database connection and account queries", "Configuration validation failed; no database connection was attempted.");
            return await WriteReportAsync(output, checks);
        }

        var effectiveConnectionString = configuration.GetConnectionString("DefaultConnection");
        var effectiveRootCertificate = configuration["Database:RootCertificate"];
        var effectiveAllowedHost = configuration["Provisioning:AllowedDatabaseHost"];
        var connectionStringMatchesProcess = string.Equals(effectiveConnectionString, processConnectionString, StringComparison.Ordinal);
        var rootCertificateMatchesProcess = string.Equals(effectiveRootCertificate, processRootCertificate, StringComparison.Ordinal);
        var allowedHostMatchesProcess = string.Equals(effectiveAllowedHost, processAllowedHost, StringComparison.Ordinal);

        AddCheck(checks, "Effective connection string source", connectionStringMatchesProcess,
            connectionStringMatchesProcess
                ? "The effective setting matches the required process-level value."
                : "The effective setting does not match ConnectionStrings__DefaultConnection.");
        AddCheck(checks, "Effective Root CA source", rootCertificateMatchesProcess,
            rootCertificateMatchesProcess
                ? "The effective setting matches the required process-level value."
                : "The effective setting does not match Database__RootCertificate.");
        AddCheck(checks, "Effective approved-host source", allowedHostMatchesProcess,
            allowedHostMatchesProcess
                ? "The effective setting matches the required process-level value."
                : "The effective setting does not match Provisioning__AllowedDatabaseHost.");

        if (!connectionStringMatchesProcess || !rootCertificateMatchesProcess || !allowedHostMatchesProcess)
        {
            AddSkipped(checks, "Npgsql target and TLS settings", "Effective configuration did not match the required process-level settings.");
            AddSkipped(checks, "Database connection and account queries", "Configuration validation failed; no database connection was attempted.");
            return await WriteReportAsync(output, checks);
        }

        NpgsqlConnectionStringBuilder suppliedBuilder;
        try
        {
            suppliedBuilder = new NpgsqlConnectionStringBuilder(processConnectionString);
        }
        catch (ArgumentException)
        {
            AddCheck(checks, "Connection string syntax", false, "The supplied connection string could not be parsed; its contents are suppressed.");
            AddHostnameDiagnostics(checks, null, effectiveAllowedHost, null);
            AddSkipped(checks, "Npgsql target and TLS settings", "Connection string parsing failed.");
            AddSkipped(checks, "Database connection and account queries", "Configuration validation failed; no database connection was attempted.");
            return await WriteReportAsync(output, checks);
        }

        var suppliedHost = suppliedBuilder.Host ?? string.Empty;
        AddHostnameDiagnostics(checks, suppliedHost, effectiveAllowedHost, processConnectionString);
        var noMultipleHosts = !suppliedHost.Contains(',') &&
            !ProvisioningDatabaseTarget.IsAmbiguousConnectionString(processConnectionString);
        var portMatches = suppliedBuilder.Port == ApprovedPort;
        var databaseMatches = string.Equals(suppliedBuilder.Database, ApprovedDatabase, StringComparison.Ordinal);
        var verifyFullEnabled = suppliedBuilder.SslMode == SslMode.VerifyFull;
        var trustServerCertificateEnabled = DatabaseConnectionConfiguration.TrustServerCertificateEnabled(suppliedBuilder);
        var trustServerCertificateSpecified = ProvisioningDatabaseTarget.HasConnectionStringKeyword(
            processConnectionString,
            "Trust Server Certificate");
        var rootCertificateIsCentralized = string.IsNullOrWhiteSpace(suppliedBuilder.RootCertificate);

        AddCheck(checks, "Single-host connection string", noMultipleHosts,
            noMultipleHosts
                ? "The connection string contains one unambiguous target."
                : "Multiple hosts or ambiguous target keywords are not allowed.");
        AddCheck(checks, "Approved database port", portMatches,
            portMatches ? "The effective port is 5432." : "The effective port must be 5432.");
        AddCheck(checks, "Approved database name", databaseMatches,
            databaseMatches ? "The effective database is artgallery." : "The effective database must be artgallery.");
        AddCheck(checks, "VerifyFull TLS mode", verifyFullEnabled,
            verifyFullEnabled ? "SSL Mode is VerifyFull." : "SSL Mode must be VerifyFull.");
        AddCheck(checks, "Centralized Root CA source", rootCertificateIsCentralized,
            rootCertificateIsCentralized
                ? "The connection string does not contain a Root Certificate keyword; Database:RootCertificate is authoritative."
                : "Remove the inline Root Certificate keyword; configure the CA only through Database:RootCertificate.");
        AddCheck(checks, "TrustServerCertificate", !trustServerCertificateEnabled,
            trustServerCertificateEnabled
                ? "TrustServerCertificate is true and is rejected; correct the source connection string."
                : trustServerCertificateSpecified
                    ? "TrustServerCertificate is explicitly false."
                    : "TrustServerCertificate is missing; the shared builder will set it explicitly to false.");

        var rootValidator = services.GetRequiredService<IApprovedSupabaseRootCertificateValidator>();
        var rootInspection = rootValidator.Inspect(processRootCertificate);
        AddCheck(checks, "Root CA file exists", rootInspection.FileExists,
            rootInspection.FileExists ? "The configured Root CA file exists." : GetRootCertificateFailure(rootInspection));
        AddCheck(checks, "Root CA file readable", rootInspection.FileReadable,
            rootInspection.FileReadable ? "The configured Root CA file is readable." : GetRootCertificateFailure(rootInspection));

        if (rootInspection.FileReadable)
        {
            AddCheck(checks, "Root CA certificate parse", rootInspection.CertificateParsed,
                rootInspection.CertificateParsed
                    ? "The Root CA file contains a parseable X.509 certificate."
                    : GetRootCertificateFailure(rootInspection));
        }
        else
        {
            AddSkipped(checks, "Root CA certificate parse", GetRootCertificateFailure(rootInspection));
        }

        if (rootInspection.CertificateParsed)
        {
            checks.Add(new PreflightCheck("STATUS", "Root CA thumbprint", rootInspection.Thumbprint!));
            checks.Add(new PreflightCheck("STATUS", "Root CA subject", rootInspection.Subject ?? "Unavailable."));
            checks.Add(new PreflightCheck("STATUS", "Root CA NotBefore UTC", FormatCertificateDate(rootInspection.NotBeforeUtc)));
            checks.Add(new PreflightCheck("STATUS", "Root CA NotAfter UTC", FormatCertificateDate(rootInspection.NotAfterUtc)));
            checks.Add(new PreflightCheck("STATUS", "Root CA HasPrivateKey", rootInspection.HasPrivateKey == true ? "true" : "false"));
            AddCheck(checks, "Root CA thumbprint", rootInspection.ThumbprintMatches,
                rootInspection.ThumbprintMatches
                    ? "The certificate thumbprint matches the approved Supabase Root CA."
                    : $"Thumbprint mismatch; expected {ApprovedRootThumbprint}.");
            AddCheck(checks, "Root CA not-before date", !rootInspection.NotYetValid,
                rootInspection.NotYetValid
                    ? $"The certificate is not valid until {FormatCertificateDate(rootInspection.NotBeforeUtc)}."
                    : "The certificate is currently within its not-before validity boundary.");
            AddCheck(checks, "Root CA expiry", !rootInspection.Expired,
                rootInspection.Expired
                    ? $"The certificate expired at {FormatCertificateDate(rootInspection.NotAfterUtc)}."
                    : "The certificate has not expired.");
        }
        else
        {
            AddSkipped(checks, "Root CA certificate metadata", GetRootCertificateFailure(rootInspection));
            AddSkipped(checks, "Root CA thumbprint and validity", GetRootCertificateFailure(rootInspection));
        }

        AddCheck(checks, "Official Supabase Root CA", rootInspection.IsApproved,
            rootInspection.IsApproved
                ? "The configured certificate matches the approved Supabase Root CA and is currently valid."
                : GetRootCertificateFailure(rootInspection));

        NpgsqlConnectionStringBuilder? effectiveBuilder = null;
        string? sharedBuilderFailure = null;
        try
        {
            effectiveBuilder = DatabaseConnectionConfiguration.CreateBuilder(configuration);
        }
        catch (InvalidOperationException exception)
        {
            sharedBuilderFailure = GetSafeBuilderFailure(exception);
        }
        catch (ArgumentException)
        {
            sharedBuilderFailure = "The shared Npgsql builder rejected the configured settings; values are suppressed.";
        }

        AddCheck(checks, "Shared Npgsql configuration", effectiveBuilder is not null,
            effectiveBuilder is not null
                ? "The shared application Npgsql builder accepted the effective settings."
                : sharedBuilderFailure ?? "The shared application Npgsql builder rejected the effective settings.");

        if (effectiveBuilder is not null)
        {
            var effectiveTargetMatches =
                string.Equals(effectiveBuilder.Host, ApprovedHost, StringComparison.OrdinalIgnoreCase) &&
                effectiveBuilder.Port == ApprovedPort &&
                string.Equals(effectiveBuilder.Database, ApprovedDatabase, StringComparison.Ordinal) &&
                effectiveBuilder.SslMode == SslMode.VerifyFull &&
                !DatabaseConnectionConfiguration.TrustServerCertificateEnabled(effectiveBuilder) &&
                string.Equals(effectiveBuilder.RootCertificate, processRootCertificate, StringComparison.Ordinal);
            AddCheck(checks, "Effective shared target and TLS policy", effectiveTargetMatches,
                effectiveTargetMatches
                    ? "The shared builder enforces the approved endpoint, VerifyFull, configured Root CA, and disabled certificate trust bypass."
                    : "The shared builder's effective endpoint or TLS settings do not match the approved policy.");
        }
        else
        {
            AddSkipped(checks, "Effective shared target and TLS policy", "The shared Npgsql builder did not accept the configuration.");
        }

        if (checks.Any(check => check.State == "FAIL"))
        {
            AddSkipped(checks, "Database connection and account queries", "Configuration validation failed; no database connection was attempted.");
            return await WriteReportAsync(output, checks);
        }

        var target = new ProvisioningDatabaseTarget(
            effectiveBuilder!.Host ?? string.Empty,
            effectiveBuilder.Port,
            effectiveBuilder.Database ?? string.Empty,
            effectiveBuilder.SslMode,
            effectiveBuilder.RootCertificate);

        InitialAccountsPreflightDatabaseResult databaseResult;
        try
        {
            using var scope = services.CreateScope();
            var operations = scope.ServiceProvider.GetRequiredService<IInitialAccountsPreflightOperations>();
            databaseResult = await operations.ReadStatusAsync(target);
        }
        catch (Exception exception) when (exception is NpgsqlException or DbException or InvalidOperationException or
            TimeoutException or IOException or ArgumentException or AuthenticationException or CryptographicException or
            FormatException or UnauthorizedAccessException or OperationCanceledException)
        {
            AddCheck(checks, "Database connection, TLS handshake, and read-only queries", false,
                $"The operation failed ({exception.GetType().Name}); exception details are suppressed.");
            AddSkipped(checks, "Connected endpoint and database identity", "The database operation did not complete successfully.");
            AddSkipped(checks, "Initial account and role status", "The database operation did not complete successfully.");
            return await WriteReportAsync(output, checks);
        }

        var endpointMatches = databaseResult.EndpointMatches;
        AddCheck(checks, "Connected endpoint and database identity", endpointMatches,
            endpointMatches
                ? $"Connected host, port, and database match {ApprovedHost}:{ApprovedPort}/{ApprovedDatabase}."
                : "The opened connection's host, port, or database identity did not match the approved target.");
        AddCheck(checks, "Client TLS certificate and hostname validation", true,
            "The connection opened under VerifyFull with the approved Root CA; Npgsql completed certificate-chain and hostname validation.");

        if (!endpointMatches)
        {
            AddSkipped(checks, "Initial account and role status", "Identity queries were not run because the connected target did not match.");
            return await WriteReportAsync(output, checks);
        }

        if (!databaseResult.IdentityQueriesCompleted)
        {
            AddCheck(checks, "Initial account and role status", false, "The read-only Identity status queries did not complete.");
            return await WriteReportAsync(output, checks);
        }

        AddCheck(checks, "Admin account absent", !databaseResult.AdminExists,
            databaseResult.AdminExists
                ? "admin@artgallery.local already exists; no account was changed."
                : "admin@artgallery.local does not exist.");
        AddCheck(checks, "Customer account absent", !databaseResult.CustomerExists,
            databaseResult.CustomerExists
                ? "usertest@artgallery.local already exists; no account was changed."
                : "usertest@artgallery.local does not exist.");
        checks.Add(new PreflightCheck("STATUS", "Admin role", databaseResult.AdminRoleExists ? "Exists; no role was changed." : "Absent; no role was created."));
        checks.Add(new PreflightCheck("STATUS", "Admin account Admin membership",
            databaseResult.AdminExists
                ? databaseResult.AdminHasAdminRole ? "Present." : "Absent."
                : "Not applicable because the account is absent."));
        checks.Add(new PreflightCheck("STATUS", "Customer account Admin membership",
            databaseResult.CustomerExists
                ? databaseResult.CustomerHasAdminRole ? "Present." : "Absent."
                : "Not applicable because the account is absent."));

        if (databaseResult.CustomerExists && databaseResult.CustomerHasAdminRole)
        {
            AddCheck(checks, "Customer is not an Admin", false,
                "usertest@artgallery.local has the Admin role; no account or role was changed.");
        }
        else
        {
            AddCheck(checks, "Customer is not an Admin", true,
                databaseResult.CustomerExists
                    ? "The existing customer account does not have the Admin role."
                    : "The customer account is absent, so it has no Admin membership.");
        }

        return await WriteReportAsync(output, checks);
    }

    private static string GetSafeBuilderFailure(InvalidOperationException exception)
    {
        if (string.Equals(exception.Message, "Trust Server Certificate must not be enabled.", StringComparison.Ordinal))
        {
            return "TrustServerCertificate is enabled; the shared Npgsql builder rejects this TLS bypass.";
        }

        if (string.Equals(exception.Message, "Root Certificate must be configured only through Database:RootCertificate.", StringComparison.Ordinal))
        {
            return "The connection string contains an inline Root Certificate; use Database:RootCertificate only.";
        }

        if (string.Equals(exception.Message, "Database:RootCertificate is not configured.", StringComparison.Ordinal))
        {
            return "Database:RootCertificate is missing.";
        }

        if (string.Equals(exception.Message, "The configured PostgreSQL Root Certificate file is unavailable.", StringComparison.Ordinal))
        {
            return "The configured Root CA file is missing or unavailable to the shared builder.";
        }

        if (string.Equals(exception.Message, "PostgreSQL connections require SSL Mode VerifyFull.", StringComparison.Ordinal))
        {
            return "The shared Npgsql builder requires SSL Mode VerifyFull.";
        }

        return "The shared Npgsql builder rejected the effective configuration; values are suppressed.";
    }

    private static void AddHostnameDiagnostics(
        List<PreflightCheck> checks,
        string? parsedHost,
        string? allowedHost,
        string? connectionString)
    {
        checks.Add(new PreflightCheck("STATUS", "Parsed connection hostname",
            parsedHost is null ? "Unavailable; connection string parsing failed." : FormatSafeHostname(parsedHost)));
        checks.Add(new PreflightCheck("STATUS", "Allowed hostname", FormatSafeHostname(allowedHost)));
        checks.Add(new PreflightCheck("STATUS", "Required approved hostname", ApprovedHost));

        var allowedHostHasWhitespace = HasLeadingOrTrailingWhitespace(allowedHost);
        AddCheck(checks, "Allowed hostname whitespace", !allowedHostHasWhitespace,
            allowedHostHasWhitespace
                ? "The allowed hostname has leading or trailing whitespace; it was not changed."
                : "The allowed hostname has no leading or trailing whitespace.");

        if (parsedHost is null)
        {
            AddSkipped(checks, "Connection hostname matches required hostname", "The parsed connection hostname is unavailable.");
            AddSkipped(checks, "Allowed hostname matches required hostname", "Connection string parsing failed.");
            AddSkipped(checks, "Connection hostname matches allowed hostname", "The parsed connection hostname is unavailable.");
            AddSkipped(checks, "Connection hostname whitespace", "The parsed connection hostname is unavailable.");
            AddCheck(checks, "Approved database host", false, "The connection hostname could not be parsed; hostname policy is not satisfied.");
            return;
        }

        var connectionHostHasWhitespace = connectionString is not null &&
            ProvisioningDatabaseTarget.HasLeadingOrTrailingWhitespaceInConnectionStringValue(
                connectionString,
                "Host", "Server", "Data Source", "Address", "Addr", "Network Address");
        var connectionMatchesRequired = string.Equals(parsedHost, ApprovedHost, StringComparison.OrdinalIgnoreCase);
        var allowedMatchesRequired = string.Equals(allowedHost, ApprovedHost, StringComparison.OrdinalIgnoreCase);
        var connectionMatchesAllowed = string.Equals(parsedHost, allowedHost, StringComparison.OrdinalIgnoreCase);

        AddCheck(checks, "Connection hostname matches required hostname", connectionMatchesRequired,
            connectionMatchesRequired ? "The parsed connection hostname matches the approved hostname."
                : "The parsed connection hostname does not match the approved hostname.");
        AddCheck(checks, "Allowed hostname matches required hostname", allowedMatchesRequired,
            allowedMatchesRequired ? "The allowed hostname matches the approved hostname."
                : "The allowed hostname does not match the approved hostname.");
        AddCheck(checks, "Connection hostname matches allowed hostname", connectionMatchesAllowed,
            connectionMatchesAllowed ? "The parsed connection hostname matches the allowed hostname."
                : "The parsed connection hostname does not match the allowed hostname.");
        AddCheck(checks, "Connection hostname whitespace", !connectionHostHasWhitespace,
            connectionHostHasWhitespace
                ? "The configured connection hostname has leading or trailing whitespace; it was not changed."
                : "The configured connection hostname has no leading or trailing whitespace.");

        var approvedHostPolicy = connectionMatchesRequired && allowedMatchesRequired &&
            connectionMatchesAllowed && !connectionHostHasWhitespace && !allowedHostHasWhitespace;
        AddCheck(checks, "Approved database host", approvedHostPolicy,
            approvedHostPolicy
                ? "Both configured hostnames match the approved hostname without surrounding whitespace."
                : "One or more hostname comparisons or whitespace checks failed; see the individual results above.");
    }

    private static bool HasLeadingOrTrailingWhitespace(string? value) =>
        !string.IsNullOrEmpty(value) &&
        (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]));

    private static string FormatSafeHostname(string? value)
    {
        if (value is null)
        {
            return "(missing)";
        }

        if (value.Length > 1024)
        {
            return "[suppressed: hostname value is too long]";
        }

        if (value.Length == 0)
        {
            return "(empty)";
        }

        var formatted = new System.Text.StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or ',' or ':' or '[' or ']')
            {
                formatted.Append(character);
            }
            else if (char.IsWhiteSpace(character))
            {
                formatted.Append("\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
            }
            else
            {
                return "[suppressed: invalid hostname characters]";
            }
        }

        return formatted.ToString();
    }

    private static string GetRootCertificateFailure(RootCertificateInspection inspection) => inspection.Status switch
    {
        RootCertificateInspectionStatus.MissingConfiguration => "Database:RootCertificate is missing.",
        RootCertificateInspectionStatus.InvalidPath => "The Root CA path must be absolute.",
        RootCertificateInspectionStatus.MissingFile => "The configured Root CA file does not exist.",
        RootCertificateInspectionStatus.Unreadable => "The configured Root CA file exists but cannot be read.",
        RootCertificateInspectionStatus.InvalidCertificate => "The Root CA file is readable but does not contain a valid PEM X.509 certificate.",
        RootCertificateInspectionStatus.ThumbprintMismatch => $"Thumbprint mismatch; expected {ApprovedRootThumbprint}.",
        RootCertificateInspectionStatus.NotYetValid => $"The certificate is not valid until {FormatCertificateDate(inspection.NotBeforeUtc)}.",
        RootCertificateInspectionStatus.Expired => $"The certificate expired at {FormatCertificateDate(inspection.NotAfterUtc)}.",
        RootCertificateInspectionStatus.PrivateKeyIncluded => "The Root CA file contains private-key material; use the public certificate file only.",
        _ => "The configured certificate is not the approved, currently valid Supabase Root CA."
    };

    private static string FormatCertificateDate(DateTime? value) =>
        value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "Unavailable.";

    private static void AddCheck(List<PreflightCheck> checks, string name, bool passed, string detail) =>
        checks.Add(new PreflightCheck(passed ? "PASS" : "FAIL", name, detail));

    private static void AddSkipped(List<PreflightCheck> checks, string name, string detail) =>
        checks.Add(new PreflightCheck("SKIPPED", name, detail));

    private static async Task<int> WriteReportAsync(TextWriter output, IReadOnlyCollection<PreflightCheck> checks)
    {
        foreach (var check in checks)
        {
            await output.WriteLineAsync($"{check.State}|{check.Name}|{check.Detail}");
        }

        var passed = checks.All(check => check.State != "FAIL");
        await output.WriteLineAsync(passed ? "OVERALL|PASS" : "OVERALL|FAIL");
        return passed ? 0 : 1;
    }

    private sealed record PreflightCheck(string State, string Name, string Detail);
}

internal interface IApprovedSupabaseRootCertificateValidator
{
    RootCertificateInspection Inspect(string? path);
}

internal enum RootCertificateInspectionStatus
{
    Approved,
    MissingConfiguration,
    InvalidPath,
    MissingFile,
    Unreadable,
    InvalidCertificate,
    ThumbprintMismatch,
    NotYetValid,
    Expired,
    PrivateKeyIncluded
}

internal sealed record RootCertificateInspection(
    RootCertificateInspectionStatus Status,
    bool FileExists,
    bool FileReadable,
    string? Thumbprint,
    string? Subject,
    DateTime? NotBeforeUtc,
    DateTime? NotAfterUtc,
    bool? HasPrivateKey,
    bool ThumbprintMatches,
    bool NotYetValid,
    bool Expired)
{
    public bool CertificateParsed => Thumbprint is not null;
    public bool IsApproved => Status == RootCertificateInspectionStatus.Approved;
}

internal sealed class ApprovedSupabaseRootCertificateValidator : IApprovedSupabaseRootCertificateValidator
{
    private static readonly string[] PrivateKeyPemLabels =
    [
        "-----BEGIN PRIVATE KEY-----",
        "-----BEGIN RSA PRIVATE KEY-----",
        "-----BEGIN EC PRIVATE KEY-----",
        "-----BEGIN DSA PRIVATE KEY-----",
        "-----BEGIN ENCRYPTED PRIVATE KEY-----",
        "-----BEGIN OPENSSH PRIVATE KEY-----"
    ];

    public RootCertificateInspection Inspect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Failure(RootCertificateInspectionStatus.MissingConfiguration);
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return Failure(RootCertificateInspectionStatus.InvalidPath);
        }

        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException)
        {
            return Failure(RootCertificateInspectionStatus.MissingFile);
        }
        catch (DirectoryNotFoundException)
        {
            return Failure(RootCertificateInspectionStatus.MissingFile);
        }
        catch (UnauthorizedAccessException)
        {
            return Failure(RootCertificateInspectionStatus.Unreadable, fileExists: true);
        }
        catch (IOException)
        {
            return Failure(RootCertificateInspectionStatus.Unreadable, fileExists: true);
        }

        try
        {
            var pem = File.ReadAllText(path);
            var privateKeyIncluded = PrivateKeyPemLabels.Any(label => pem.Contains(label, StringComparison.Ordinal));
            using var certificate = X509Certificate2.CreateFromPem(pem);
            var now = DateTime.UtcNow;
            var thumbprint = certificate.Thumbprint ?? string.Empty;
            var subject = certificate.Subject.Replace('\r', ' ').Replace('\n', ' ');
            if (subject.Length > 512)
            {
                subject = subject[..512];
            }

            var notBeforeUtc = certificate.NotBefore.ToUniversalTime();
            var notAfterUtc = certificate.NotAfter.ToUniversalTime();
            var hasPrivateKey = certificate.HasPrivateKey || privateKeyIncluded;
            var thumbprintMatches = string.Equals(
                thumbprint,
                InitialAccountsPreflightCommand.ApprovedRootThumbprint,
                StringComparison.OrdinalIgnoreCase);
            var notYetValid = notBeforeUtc > now;
            var expired = notAfterUtc < now;
            var status = notYetValid
                ? RootCertificateInspectionStatus.NotYetValid
                : expired
                    ? RootCertificateInspectionStatus.Expired
                    : !thumbprintMatches
                        ? RootCertificateInspectionStatus.ThumbprintMismatch
                        : hasPrivateKey
                            ? RootCertificateInspectionStatus.PrivateKeyIncluded
                            : RootCertificateInspectionStatus.Approved;

            return new RootCertificateInspection(
                status,
                true,
                true,
                thumbprint,
                subject,
                notBeforeUtc,
                notAfterUtc,
                hasPrivateKey,
                thumbprintMatches,
                notYetValid,
                expired);
        }
        catch (FileNotFoundException)
        {
            return Failure(RootCertificateInspectionStatus.MissingFile);
        }
        catch (DirectoryNotFoundException)
        {
            return Failure(RootCertificateInspectionStatus.MissingFile);
        }
        catch (UnauthorizedAccessException)
        {
            return Failure(RootCertificateInspectionStatus.Unreadable, fileExists: true);
        }
        catch (IOException)
        {
            return Failure(RootCertificateInspectionStatus.Unreadable, fileExists: true);
        }
        catch (ArgumentException)
        {
            return Failure(RootCertificateInspectionStatus.InvalidCertificate, fileExists: true, fileReadable: true);
        }
        catch (CryptographicException)
        {
            return Failure(RootCertificateInspectionStatus.InvalidCertificate, fileExists: true, fileReadable: true);
        }
        catch (FormatException)
        {
            return Failure(RootCertificateInspectionStatus.InvalidCertificate, fileExists: true, fileReadable: true);
        }
    }

    private static RootCertificateInspection Failure(
        RootCertificateInspectionStatus status,
        bool fileExists = false,
        bool fileReadable = false) =>
        new(status, fileExists, fileReadable, null, null, null, null, null, false, false, false);
}

internal interface IInitialAccountsPreflightOperations
{
    Task<InitialAccountsPreflightDatabaseResult> ReadStatusAsync(ProvisioningDatabaseTarget target);
}

internal sealed record InitialAccountsPreflightDatabaseResult(
    bool EndpointMatches,
    bool IdentityQueriesCompleted,
    bool AdminExists,
    bool AdminHasAdminRole,
    bool CustomerExists,
    bool CustomerHasAdminRole,
    bool AdminRoleExists);

internal sealed class EfInitialAccountsPreflightOperations(
    AppDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager) : IInitialAccountsPreflightOperations
{
    public async Task<InitialAccountsPreflightDatabaseResult> ReadStatusAsync(ProvisioningDatabaseTarget target)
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
                return new InitialAccountsPreflightDatabaseResult(false, false, false, false, false, false, false);
            }

            var identityStatus = await InitialAccountsPreflightIdentityReader.ReadStatusAsync(userManager, roleManager);
            return new InitialAccountsPreflightDatabaseResult(
                true,
                true,
                identityStatus.AdminExists,
                identityStatus.AdminHasAdminRole,
                identityStatus.CustomerExists,
                identityStatus.CustomerHasAdminRole,
                identityStatus.AdminRoleExists);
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

internal sealed record InitialAccountsIdentityStatus(
    bool AdminExists,
    bool AdminHasAdminRole,
    bool CustomerExists,
    bool CustomerHasAdminRole,
    bool AdminRoleExists);

internal static class InitialAccountsPreflightIdentityReader
{
    private const string AdminEmail = "admin@artgallery.local";
    private const string CustomerEmail = "usertest@artgallery.local";
    private const string AdminRoleName = "Admin";

    public static async Task<InitialAccountsIdentityStatus> ReadStatusAsync(
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole<Guid>> roleManager)
    {
        var admin = await userManager.FindByEmailAsync(AdminEmail);
        var customer = await userManager.FindByEmailAsync(CustomerEmail);
        var adminRoleExists = await roleManager.RoleExistsAsync(AdminRoleName);
        var adminHasAdminRole = admin is not null && await userManager.IsInRoleAsync(admin, AdminRoleName);
        var customerHasAdminRole = customer is not null && await userManager.IsInRoleAsync(customer, AdminRoleName);

        return new InitialAccountsIdentityStatus(
            admin is not null,
            adminHasAdminRole,
            customer is not null,
            customerHasAdminRole,
            adminRoleExists);
    }
}
