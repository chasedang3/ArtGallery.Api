using ArtGallery.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using System.Data;

namespace ArtGallery.Api.Provisioning;

internal interface IProvisioningDatabaseSession
{
    Task<IProvisioningTransaction> BeginAsync(ProvisioningDatabaseTarget target);
}

internal interface IProvisioningTransaction : IAsyncDisposable
{
    Task CommitAsync();
    Task RollbackAsync();
}

internal interface IProvisioningDatabaseStartupOperations
{
    void ValidateConfiguredTarget(ProvisioningDatabaseTarget target);
    Task OpenConnectionAsync();
    Task VerifyOpenedTargetAsync(ProvisioningDatabaseTarget target);
    Task<IDbContextTransaction> BeginTransactionAsync();
    Task CloseConnectionAsync();
}

internal sealed class EfProvisioningDatabaseSession(
    IProvisioningDatabaseStartupOperations operations) : IProvisioningDatabaseSession
{
    public async Task<IProvisioningTransaction> BeginAsync(ProvisioningDatabaseTarget target)
    {
        operations.ValidateConfiguredTarget(target);

        var stage = ProvisioningStartupStage.OpeningPostgreSqlConnection;
        var connectionOpenAttempted = false;
        IDbContextTransaction? efTransaction = null;
        IProvisioningTransaction? transaction = null;

        try
        {
            connectionOpenAttempted = true;
            await operations.OpenConnectionAsync();

            stage = ProvisioningStartupStage.VerifyingOpenedEndpointDatabaseAndTls;
            await operations.VerifyOpenedTargetAsync(target);

            stage = ProvisioningStartupStage.StartingEfCoreTransaction;
            efTransaction = await operations.BeginTransactionAsync();
            transaction = new EfProvisioningTransaction(efTransaction);
            efTransaction = null;
            return transaction;
        }
        catch (Exception startupException)
        {
            var cleanupFailures = new List<ProvisioningCleanupFailure>();
            var rollbackAttempted = false;
            var rollbackSucceeded = false;
            var transactionDisposeAttempted = false;
            var transactionDisposeSucceeded = false;
            var connectionCloseAttempted = false;
            var connectionCloseSucceeded = false;

            if (transaction is not null || efTransaction is not null)
            {
                rollbackAttempted = true;
                try
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync();
                    }
                    else
                    {
                        await efTransaction!.RollbackAsync();
                    }

                    rollbackSucceeded = true;
                }
                catch (Exception rollbackException)
                {
                    cleanupFailures.Add(new ProvisioningCleanupFailure("transaction rollback", rollbackException));
                }

                transactionDisposeAttempted = true;
                try
                {
                    if (transaction is not null)
                    {
                        await transaction.DisposeAsync();
                    }
                    else
                    {
                        await efTransaction!.DisposeAsync();
                    }

                    transactionDisposeSucceeded = true;
                }
                catch (Exception disposeException)
                {
                    cleanupFailures.Add(new ProvisioningCleanupFailure("transaction disposal", disposeException));
                }
            }

            if (connectionOpenAttempted)
            {
                connectionCloseAttempted = true;
                try
                {
                    await operations.CloseConnectionAsync();
                    connectionCloseSucceeded = true;
                }
                catch (Exception closeException)
                {
                    cleanupFailures.Add(new ProvisioningCleanupFailure("connection close", closeException));
                }
            }

            throw new ProvisioningDatabaseStartupException(
                stage,
                startupException,
                rollbackAttempted,
                rollbackSucceeded,
                transactionDisposeAttempted,
                transactionDisposeSucceeded,
                connectionCloseAttempted,
                connectionCloseSucceeded,
                cleanupFailures);
        }
    }
}

internal sealed class EfProvisioningDatabaseStartupOperations(AppDbContext dbContext)
    : IProvisioningDatabaseStartupOperations
{
    public void ValidateConfiguredTarget(ProvisioningDatabaseTarget target)
    {
        var connection = dbContext.Database.GetDbConnection();
        if (connection is not NpgsqlConnection npgsqlConnection)
        {
            throw new InvalidOperationException("Provisioning requires the configured Npgsql connection.");
        }

        NpgsqlConnectionStringBuilder configuredTarget;
        try
        {
            configuredTarget = new NpgsqlConnectionStringBuilder(connection.ConnectionString);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("The active database connection no longer matches the confirmed target.");
        }

        if (!target.Matches(configuredTarget))
        {
            throw new InvalidOperationException("The active database connection no longer matches the confirmed target.");
        }
    }

    public Task OpenConnectionAsync() => dbContext.Database.OpenConnectionAsync();

    public async Task VerifyOpenedTargetAsync(ProvisioningDatabaseTarget target)
    {
        var connection = GetNpgsqlConnection();
        string database;

        // VerifyFull and the configured Root CA are enforced before opening; pooler-side pg_stat_ssl is not client TLS evidence.
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT current_database()";
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                throw new InvalidOperationException("The opened PostgreSQL connection did not return its database identity.");
            }

            database = reader.GetString(0);
        }

        ValidateOpenedConnection(
            target,
            connection.Host,
            connection.Port,
            database);
    }

    internal static void ValidateOpenedConnection(
        ProvisioningDatabaseTarget target,
        string? host,
        int port,
        string database)
    {
        if (!string.Equals(host, target.Host, StringComparison.OrdinalIgnoreCase) ||
            port != target.Port ||
            !string.Equals(database, target.Database, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The opened database endpoint or identity does not match the confirmed target.");
        }

        if (target.SslMode != SslMode.VerifyFull)
        {
            throw new InvalidOperationException("The opened Npgsql connection was not configured with the required VerifyFull mode.");
        }
    }

    public Task<IDbContextTransaction> BeginTransactionAsync() =>
        dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

    public async Task CloseConnectionAsync()
    {
        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != ConnectionState.Closed)
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }

    private NpgsqlConnection GetNpgsqlConnection()
    {
        var connection = dbContext.Database.GetDbConnection();
        return connection as NpgsqlConnection ??
            throw new InvalidOperationException("Provisioning requires the configured Npgsql connection.");
    }
}

internal sealed class EfProvisioningTransaction(IDbContextTransaction transaction) : IProvisioningTransaction
{
    private bool _completed;

    public async Task CommitAsync()
    {
        await transaction.CommitAsync();
        _completed = true;
    }

    public async Task RollbackAsync()
    {
        if (_completed)
        {
            return;
        }

        await transaction.RollbackAsync();
        _completed = true;
    }

    public async ValueTask DisposeAsync()
    {
        Exception? rollbackException = null;
        if (!_completed)
        {
            try
            {
                await transaction.RollbackAsync();
                _completed = true;
            }
            catch (Exception exception)
            {
                rollbackException = exception;
            }
        }

        try
        {
            await transaction.DisposeAsync();
        }
        catch (Exception disposeException)
        {
            if (rollbackException is not null)
            {
                throw new AggregateException("Transaction rollback and disposal failed.", rollbackException, disposeException);
            }

            throw;
        }

        if (rollbackException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(rollbackException).Throw();
        }
    }
}
