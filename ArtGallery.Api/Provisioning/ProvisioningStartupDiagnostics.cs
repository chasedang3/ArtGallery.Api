using Npgsql;
using System.Data.Common;
using System.Text.RegularExpressions;

namespace ArtGallery.Api.Provisioning;

internal enum ProvisioningStartupStage
{
    OpeningPostgreSqlConnection,
    VerifyingOpenedEndpointDatabaseAndTls,
    StartingEfCoreTransaction
}

internal sealed record ProvisioningCleanupFailure(string Stage, Exception Exception);

internal sealed class ProvisioningDatabaseStartupException : Exception
{
    public ProvisioningDatabaseStartupException(
        ProvisioningStartupStage stage,
        Exception startupException,
        bool rollbackAttempted,
        bool rollbackSucceeded,
        bool transactionDisposeAttempted,
        bool transactionDisposeSucceeded,
        bool connectionCloseAttempted,
        bool connectionCloseSucceeded,
        IReadOnlyList<ProvisioningCleanupFailure> cleanupFailures)
        : base("Provisioning database startup failed.", startupException)
    {
        Stage = stage;
        RollbackAttempted = rollbackAttempted;
        RollbackSucceeded = rollbackSucceeded;
        TransactionDisposeAttempted = transactionDisposeAttempted;
        TransactionDisposeSucceeded = transactionDisposeSucceeded;
        ConnectionCloseAttempted = connectionCloseAttempted;
        ConnectionCloseSucceeded = connectionCloseSucceeded;
        CleanupFailures = cleanupFailures;
    }

    public ProvisioningStartupStage Stage { get; }
    public Exception StartupException => InnerException!;
    public bool RollbackAttempted { get; }
    public bool RollbackSucceeded { get; }
    public bool TransactionDisposeAttempted { get; }
    public bool TransactionDisposeSucceeded { get; }
    public bool ConnectionCloseAttempted { get; }
    public bool ConnectionCloseSucceeded { get; }
    public IReadOnlyList<ProvisioningCleanupFailure> CleanupFailures { get; }
}

internal static class ProvisioningStartupDiagnostics
{
    private const int MaximumMessageLength = 512;
    private static readonly Regex PostgreSqlUri = new(
        """(?i)\bpostgres(?:ql)?://[^\s"'<>]+""",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ConnectionDetails = new(
        """(?i)\b(?:connection\s*strings?(?:__defaultconnection)?|host|server|port|database|initial\s+catalog|username|user\s*id|password|pwd|ssl\s*mode|trust\s+server\s+certificate)\s*=\s*[^\r\n]*""",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CredentialAssignment = new(
        """(?i)\b(?:user(?:name)?|user\s*id|uid|password|passwd|pwd|token|secret(?:[_ -]?key)?|access[_ -]?token|api[_ -]?(?:key|secret)|client[_ -]?secret|jwt[_ -]?secret)\s*[:=]\s*(?:"[^"]*"|'[^']*'|[^;\s,]+)""",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex UserIdentifier = new(
        """(?i)\buser\s+(?:'[^']+'|"[^"]+"|[a-z0-9._@+-]+)""",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex BearerToken = new(
        @"(?i)\bbearer\s+[^\s,;]+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(
        @"\s+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string Format(ProvisioningDatabaseStartupException failure)
    {
        var original = failure.StartupException;
        var exceptionChain = EnumerateExceptions(original).ToArray();
        var npgsqlException = exceptionChain.OfType<NpgsqlException>().FirstOrDefault();
        var sqlState = exceptionChain
            .OfType<DbException>()
            .Select(exception => exception.SqlState)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "n/a";
        var detail = Sanitize(original.InnerException?.Message ?? original.Message);
        var status = failure.RollbackAttempted
            ? failure.RollbackSucceeded ? "startup transaction rollback succeeded" : "startup transaction rollback did not succeed"
            : "no startup transaction was returned for rollback";
        var connectionStatus = failure.ConnectionCloseAttempted
            ? failure.ConnectionCloseSucceeded ? "connection cleanup succeeded" : "connection cleanup did not succeed"
            : "connection cleanup was not needed";
        var disposalStatus = failure.TransactionDisposeAttempted
            ? failure.TransactionDisposeSucceeded ? "transaction disposal succeeded" : "transaction disposal did not succeed"
            : "no transaction object required disposal";

        return $"Provisioning startup failed at {failure.Stage} (exception={original.GetType().Name}; NpgsqlException={npgsqlException?.GetType().Name ?? "n/a"}; SQLSTATE={sqlState}; detail={detail}). {status}; {disposalStatus}; {connectionStatus}.";
    }

    public static string FormatCleanupFailure(ProvisioningCleanupFailure failure)
    {
        var chain = EnumerateExceptions(failure.Exception).ToArray();
        var npgsqlException = chain.OfType<NpgsqlException>().FirstOrDefault();
        var sqlState = chain
            .OfType<DbException>()
            .Select(exception => exception.SqlState)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "n/a";
        var detail = Sanitize(failure.Exception.InnerException?.Message ?? failure.Exception.Message);
        return $"Startup cleanup failed during {failure.Stage} (exception={failure.Exception.GetType().Name}; NpgsqlException={npgsqlException?.GetType().Name ?? "n/a"}; SQLSTATE={sqlState}; detail={detail}).";
    }

    internal static string Sanitize(string message)
    {
        var sanitized = PostgreSqlUri.Replace(message, "[PostgreSQL URI redacted]");
        sanitized = ConnectionDetails.Replace(sanitized, "[connection details redacted]");
        sanitized = CredentialAssignment.Replace(sanitized, "[credential redacted]");
        sanitized = UserIdentifier.Replace(sanitized, "user [redacted]");
        sanitized = BearerToken.Replace(sanitized, "Bearer [redacted]");
        sanitized = new string(sanitized.Select(character => char.IsControl(character) ? ' ' : character).ToArray());
        sanitized = Whitespace.Replace(sanitized, " ").Trim();

        return sanitized.Length <= MaximumMessageLength
            ? sanitized
            : sanitized[..MaximumMessageLength];
    }

    private static IEnumerable<Exception> EnumerateExceptions(Exception exception)
    {
        var pending = new Stack<Exception>();
        pending.Push(exception);
        while (pending.TryPop(out var current))
        {
            yield return current;
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    pending.Push(inner);
                }
            }
            else if (current.InnerException is not null)
            {
                pending.Push(current.InnerException);
            }
        }
    }
}
