using ArtGallery.Api.Provisioning;

namespace ArtGallery.Api.AuthorizationTests;

internal sealed class InMemoryProvisioningDatabaseSession(
    InMemoryIdentityUserStore users,
    InMemoryIdentityRoleStore roles) : IProvisioningDatabaseSession
{
    public bool RejectBegin { get; set; }
    public Exception? BeginFailure { get; set; }
    public bool FailRollback { get; set; }
    public bool FailDispose { get; set; }

    public int BeginCount { get; private set; }
    public InMemoryProvisioningTransaction? LastTransaction { get; private set; }

    public Task<IProvisioningTransaction> BeginAsync(ProvisioningDatabaseTarget target)
    {
        BeginCount++;
        if (RejectBegin)
        {
            throw new InvalidOperationException("Test-only endpoint verification failure.");
        }

        if (BeginFailure is not null)
        {
            throw BeginFailure;
        }

        var transaction = new InMemoryProvisioningTransaction(
            users,
            roles,
            users.CaptureSnapshot(),
            roles.CaptureSnapshot())
        {
            FailRollback = FailRollback,
            FailDispose = FailDispose
        };
        LastTransaction = transaction;
        return Task.FromResult<IProvisioningTransaction>(transaction);
    }
}

internal sealed class InMemoryProvisioningTransaction(
    InMemoryIdentityUserStore users,
    InMemoryIdentityRoleStore roles,
    InMemoryIdentityUserStore.Snapshot userSnapshot,
    InMemoryIdentityRoleStore.Snapshot roleSnapshot) : IProvisioningTransaction
{
    private bool _completed;

    public bool FailRollback { get; set; }
    public bool FailDispose { get; set; }
    public int RollbackCount { get; private set; }
    public int DisposeCount { get; private set; }

    public Task CommitAsync()
    {
        _completed = true;
        return Task.CompletedTask;
    }

    public Task RollbackAsync()
    {
        RollbackCount++;
        if (_completed)
        {
            return Task.CompletedTask;
        }

        if (FailRollback)
        {
            throw new InvalidOperationException("Test-only rollback failure.");
        }

        users.RestoreSnapshot(userSnapshot);
        roles.RestoreSnapshot(roleSnapshot);
        _completed = true;

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await RollbackAsync();
        }
        finally
        {
            DisposeCount++;
            if (FailDispose)
            {
                throw new InvalidOperationException("Test-only transaction disposal failure.");
            }
        }
    }
}
