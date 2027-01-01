using Microsoft.Extensions.Configuration;
using ArtGallery.Api.Data;
using Npgsql;
using System.Net;
using System.Text.RegularExpressions;

namespace ArtGallery.Api.Provisioning;

internal sealed record ProvisioningDatabaseTarget(
    string Host,
    int Port,
    string Database,
    SslMode SslMode,
    string? RootCertificate = null)
{
    private const int ApprovedProvisioningPort = 5432;

    private static readonly Regex DirectHostPattern = new(
        @"^db\.[a-z0-9]{20}\.supabase\.co$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PoolerHostPattern = new(
        @"^[a-z0-9]+-[0-9]+-[a-z0-9]+(?:-[a-z0-9]+)*\.pooler\.supabase\.com$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[][] TargetKeywordGroups =
    [
        ["host", "server", "datasource", "address", "addr", "networkaddress"],
        ["port"],
        ["database", "initialcatalog"],
        ["sslmode"],
        ["trustservercertificate"],
        ["rootcertificate"]
    ];

    public string ConfirmationText => $"{Host}:{Port}/{Database}|SslMode={SslMode}";

    public static async Task<ProvisioningDatabaseTarget?> ResolveAndConfirmAsync(
        IConfiguration configuration,
        TextReader input,
        TextWriter output)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            await output.WriteLineAsync("Provisioning aborted: ConnectionStrings:DefaultConnection is not configured.");
            return null;
        }

        if (IsAmbiguousConnectionString(connectionString))
        {
            await output.WriteLineAsync("Provisioning aborted: the configured PostgreSQL target is ambiguous or uses an unsupported format.");
            return null;
        }

        NpgsqlConnectionStringBuilder parsed;
        try
        {
            parsed = DatabaseConnectionConfiguration.CreateBuilder(configuration);
        }
        catch (InvalidOperationException)
        {
            await output.WriteLineAsync("Provisioning aborted: the configured host, port, database, or TLS settings do not match the approved target policy.");
            return null;
        }

        var host = parsed.Host?.Trim() ?? string.Empty;
        var expectedHost = configuration["Provisioning:AllowedDatabaseHost"]?.Trim();
        var isDirectHost = DirectHostPattern.IsMatch(host);
        var isPoolerHost = PoolerHostPattern.IsMatch(host);
        var portIsAllowed = parsed.Port == ApprovedProvisioningPort;
        var hostIsAllowed = (isDirectHost || isPoolerHost) &&
            !IPAddress.TryParse(host, out _) &&
            !host.Contains(',') &&
            !host.Any(char.IsWhiteSpace) &&
            !string.IsNullOrWhiteSpace(expectedHost) &&
            string.Equals(host, expectedHost, StringComparison.OrdinalIgnoreCase);
        var database = parsed.Database ?? string.Empty;
        var target = new ProvisioningDatabaseTarget(host, parsed.Port, database, parsed.SslMode, parsed.RootCertificate);
        var displayHost = (isDirectHost || isPoolerHost) && host.Length <= 253 ? host : "[unverified]";
        var displayDatabase = string.Equals(database, "artgallery", StringComparison.Ordinal)
            ? database
            : "[unverified]";

        await output.WriteLineAsync("Resolved database target:");
        await output.WriteLineAsync($"Host: {displayHost}");
        await output.WriteLineAsync($"Port: {target.Port}");
        await output.WriteLineAsync($"Database: {displayDatabase}");
        await output.WriteLineAsync($"SSL mode: {target.SslMode}");

        if (!hostIsAllowed || !portIsAllowed ||
            !string.Equals(target.Database, "artgallery", StringComparison.Ordinal) ||
            target.SslMode != SslMode.VerifyFull ||
            DatabaseConnectionConfiguration.TrustServerCertificateEnabled(parsed))
        {
            await output.WriteLineAsync("Provisioning aborted: the configured host, port, database, or TLS settings do not match the approved target policy.");
            return null;
        }

        await output.WriteAsync($"Type exactly '{target.ConfirmationText}' to confirm this endpoint: ");
        await output.FlushAsync();
        if (!string.Equals(await input.ReadLineAsync(), target.ConfirmationText, StringComparison.Ordinal))
        {
            await output.WriteLineAsync("Provisioning aborted; endpoint confirmation did not match.");
            return null;
        }

        return target;
    }

    internal static bool IsAmbiguousConnectionString(string connectionString) =>
        connectionString.Contains("://", StringComparison.Ordinal) ||
        HasDuplicateTargetKeywords(connectionString);

    internal static bool HasConnectionStringKeyword(string connectionString, string keyword)
    {
        var normalizedKeyword = NormalizeKeyword(keyword);
        return SplitConnectionString(connectionString).Any(segment =>
        {
            var equalsIndex = segment.IndexOf('=');
            return equalsIndex > 0 &&
                string.Equals(NormalizeKeyword(segment[..equalsIndex]), normalizedKeyword, StringComparison.OrdinalIgnoreCase);
        });
    }

    internal static bool HasLeadingOrTrailingWhitespaceInConnectionStringValue(
        string connectionString,
        params string[] keywords)
    {
        var normalizedKeywords = keywords.Select(NormalizeKeyword).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SplitConnectionString(connectionString).Any(segment =>
        {
            var equalsIndex = segment.IndexOf('=');
            if (equalsIndex <= 0 || !normalizedKeywords.Contains(NormalizeKeyword(segment[..equalsIndex])))
            {
                return false;
            }

            var value = segment[(equalsIndex + 1)..];
            var quoteTrimmed = value.Trim();
            if (quoteTrimmed.Length >= 2 &&
                quoteTrimmed[0] is '\'' or '"' &&
                quoteTrimmed[^1] == quoteTrimmed[0])
            {
                value = quoteTrimmed[1..^1];
            }

            return value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]));
        });
    }

    public bool Matches(NpgsqlConnectionStringBuilder connectionString)
    {
        var host = connectionString.Host ?? string.Empty;
        return string.Equals(host, Host, StringComparison.OrdinalIgnoreCase) &&
        connectionString.Port == Port &&
        string.Equals(connectionString.Database, Database, StringComparison.Ordinal) &&
        connectionString.SslMode == SslMode.VerifyFull &&
        !DatabaseConnectionConfiguration.TrustServerCertificateEnabled(connectionString) &&
        string.Equals(connectionString.RootCertificate, RootCertificate, StringComparison.Ordinal) &&
        !host.Contains(',');
    }

    private static bool HasDuplicateTargetKeywords(string connectionString)
    {
        var values = new HashSet<string>[TargetKeywordGroups.Length];
        for (var index = 0; index < values.Length; index++)
        {
            values[index] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var segment in SplitConnectionString(connectionString))
        {
            var equalsIndex = segment.IndexOf('=');
            if (equalsIndex <= 0)
            {
                continue;
            }

            var keyword = NormalizeKeyword(segment[..equalsIndex]);
            for (var groupIndex = 0; groupIndex < TargetKeywordGroups.Length; groupIndex++)
            {
                if (TargetKeywordGroups[groupIndex].Contains(keyword, StringComparer.OrdinalIgnoreCase) &&
                    !values[groupIndex].Add(keyword))
                {
                    return true;
                }

                if (TargetKeywordGroups[groupIndex].Contains(keyword, StringComparer.OrdinalIgnoreCase) &&
                    values[groupIndex].Count > 1)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> SplitConnectionString(string value)
    {
        var start = 0;
        var quote = '\0';
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (quote != '\0')
            {
                if (current == quote)
                {
                    if (index + 1 < value.Length && value[index + 1] == quote)
                    {
                        index++;
                    }
                    else
                    {
                        quote = '\0';
                    }
                }
            }
            else if (current is '\'' or '"')
            {
                quote = current;
            }
            else if (current == ';')
            {
                yield return value[start..index];
                start = index + 1;
            }
        }

        yield return value[start..];
    }

    private static string NormalizeKeyword(string value) =>
        string.Concat(value.Where(char.IsLetterOrDigit));
}
