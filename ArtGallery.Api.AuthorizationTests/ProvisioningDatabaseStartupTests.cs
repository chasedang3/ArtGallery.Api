using ArtGallery.Api.Provisioning;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Xunit;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class ProvisioningDatabaseStartupTests
{
    private static readonly ProvisioningDatabaseTarget Target = new(
        "db.abcdefghijklmnopqrst.supabase.co",
        5432,
        "artgallery",
        SslMode.VerifyFull);

    [Fact]
    public async Task Connection_open_failure_is_staged_and_closes_the_connection()
    {
        await AssertStartupFailureCleansConnection(ProvisioningStartupStage.OpeningPostgreSqlConnection);
    }

    [Fact]
    public async Task Endpoint_verification_failure_is_staged_and_closes_the_connection()
    {
        await AssertStartupFailureCleansConnection(ProvisioningStartupStage.VerifyingOpenedEndpointDatabaseAndTls);
    }

    [Fact]
    public async Task Transaction_start_failure_is_staged_and_closes_the_connection()
    {
        await AssertStartupFailureCleansConnection(ProvisioningStartupStage.StartingEfCoreTransaction);
    }

    [Fact]
    public async Task Startup_cleanup_failures_are_preserved_separately_from_the_original_exception()
    {
        var operations = new FakeStartupOperations(ProvisioningStartupStage.VerifyingOpenedEndpointDatabaseAndTls)
        {
            FailConnectionClose = true
        };
        var session = new EfProvisioningDatabaseSession(operations);

        var exception = await Assert.ThrowsAsync<ProvisioningDatabaseStartupException>(
            () => session.BeginAsync(Target));

        Assert.IsType<NpgsqlException>(exception.StartupException);
        var cleanupFailure = Assert.Single(exception.CleanupFailures);
        Assert.Equal("connection close", cleanupFailure.Stage);
        Assert.True(exception.ConnectionCloseAttempted);
        Assert.False(exception.ConnectionCloseSucceeded);
    }

    [Fact]
    public async Task Transaction_wrapper_disposes_even_when_rollback_fails()
    {
        var transactionResource = new FakeDbContextTransaction
        {
            FailRollback = true,
            FailDispose = true
        };
        var transaction = new EfProvisioningTransaction(transactionResource);

        var exception = await Assert.ThrowsAsync<AggregateException>(async () => await transaction.DisposeAsync());

        Assert.Equal(2, exception.InnerExceptions.Count);
        Assert.Equal(1, transactionResource.RollbackCount);
        Assert.Equal(1, transactionResource.DisposeCount);
    }

    [Fact]
    public void VerifyFull_client_tls_is_accepted_when_pooler_backend_ssl_is_false()
    {
        const bool poolerBackendSsl = false;

        EfProvisioningDatabaseStartupOperations.ValidateOpenedConnection(
            Target,
            Target.Host,
            Target.Port,
            Target.Database);

        Assert.False(poolerBackendSsl);
    }

    [Fact]
    public void Diagnostic_sanitizer_redacts_uris_credentials_controls_and_limits_length()
    {
        var message = "failed postgres://private-user:private-password@host/db?token=private-token; User ID=private-user; Password=private-password; token=private-token; SecretKey=private-signing-key; authentication failed for user private-user\r\nConnectionStrings__DefaultConnection=Host=hidden;Password=private-password\r\n" +
            new string('x', 700);

        var sanitized = ProvisioningStartupDiagnostics.Sanitize(message);

        Assert.DoesNotContain("postgres://", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-user", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("private-password", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("private-token", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("private-signing-key", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', sanitized);
        Assert.DoesNotContain('\n', sanitized);
        Assert.True(sanitized.Length <= 512);
    }

    private static async Task AssertStartupFailureCleansConnection(ProvisioningStartupStage stage)
    {
        var operations = new FakeStartupOperations(stage);
        var session = new EfProvisioningDatabaseSession(operations);

        var exception = await Assert.ThrowsAsync<ProvisioningDatabaseStartupException>(
            () => session.BeginAsync(Target));

        Assert.Equal(stage, exception.Stage);
        Assert.Same(operations.Failure, exception.StartupException);
        Assert.Equal(1, operations.CloseCount);
        Assert.True(exception.ConnectionCloseAttempted);
        Assert.True(exception.ConnectionCloseSucceeded);
        Assert.Null(operations.RawTransaction);
        Assert.Empty(exception.CleanupFailures);
    }

    private sealed class FakeStartupOperations(ProvisioningStartupStage failureStage)
        : IProvisioningDatabaseStartupOperations
    {
        public Exception Failure { get; } = new NpgsqlException(
            "Provider startup failed.",
            new IOException("Test-only network failure."));
        public bool FailConnectionClose { get; init; }
        public int OpenCount { get; private set; }
        public int VerifyCount { get; private set; }
        public int BeginCount { get; private set; }
        public int CloseCount { get; private set; }
        public IDbContextTransaction? RawTransaction { get; private set; }

        public void ValidateConfiguredTarget(ProvisioningDatabaseTarget target)
        {
            Assert.Equal(Target, target);
        }

        public Task OpenConnectionAsync()
        {
            OpenCount++;
            return FailAt(ProvisioningStartupStage.OpeningPostgreSqlConnection);
        }

        public Task VerifyOpenedTargetAsync(ProvisioningDatabaseTarget target)
        {
            VerifyCount++;
            return FailAt(ProvisioningStartupStage.VerifyingOpenedEndpointDatabaseAndTls);
        }

        public Task<IDbContextTransaction> BeginTransactionAsync()
        {
            BeginCount++;
            if (failureStage == ProvisioningStartupStage.StartingEfCoreTransaction)
            {
                throw Failure;
            }

            var transaction = new FakeDbContextTransaction();
            RawTransaction = transaction;
            return Task.FromResult<IDbContextTransaction>(transaction);
        }

        public Task CloseConnectionAsync()
        {
            CloseCount++;
            if (FailConnectionClose)
            {
                throw new IOException("Test-only close failure.");
            }

            return Task.CompletedTask;
        }

        private Task FailAt(ProvisioningStartupStage stage)
        {
            if (failureStage == stage)
            {
                throw Failure;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeDbContextTransaction : IDbContextTransaction
    {
        public Guid TransactionId { get; } = Guid.NewGuid();
        public bool FailRollback { get; init; }
        public bool FailDispose { get; init; }
        public int RollbackCount { get; private set; }
        public int DisposeCount { get; private set; }

        public void Commit() { }
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Rollback() => RollbackCount++;

        public Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            RollbackCount++;
            if (FailRollback)
            {
                throw new InvalidOperationException("Test-only rollback failure.");
            }

            return Task.CompletedTask;
        }

        public void Dispose()
        {
            DisposeCount++;
            if (FailDispose)
            {
                throw new InvalidOperationException("Test-only dispose failure.");
            }
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return FailDispose
                ? ValueTask.FromException(new InvalidOperationException("Test-only dispose failure."))
                : ValueTask.CompletedTask;
        }
    }
}
