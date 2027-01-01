using Microsoft.AspNetCore.Identity;
using System.Security.Claims;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class InMemoryIdentityRoleStore : IRoleStore<IdentityRole<Guid>>, IRoleClaimStore<IdentityRole<Guid>>
{
    private readonly Dictionary<Guid, IdentityRole<Guid>> _roles = new();
    private readonly Dictionary<Guid, List<Claim>> _claims = new();

    public bool FailCreate { get; set; }

    public bool ThrowBeforeCreate { get; set; }

    public bool ThrowAfterCreate { get; set; }

    public bool FailDelete { get; set; }

    public bool AddClaimOnCreate { get; set; }

    public Action<IdentityRole<Guid>>? BeforeCreate { get; set; }

    public Action<IdentityRole<Guid>>? AfterPersist { get; set; }

    public IReadOnlyCollection<IdentityRole<Guid>> Roles => _roles.Values.ToArray();

    internal Snapshot CaptureSnapshot() => new(
        _roles.Keys.ToHashSet(),
        _claims.ToDictionary(pair => pair.Key, pair => pair.Value.ToList()));

    internal void RestoreSnapshot(Snapshot snapshot)
    {
        foreach (var roleId in _roles.Keys.Except(snapshot.RoleIds).ToArray())
        {
            _roles.Remove(roleId);
        }

        _claims.Clear();
        foreach (var pair in snapshot.ClaimsByRole)
        {
            _claims[pair.Key] = pair.Value.ToList();
        }
    }

    internal sealed record Snapshot(HashSet<Guid> RoleIds, Dictionary<Guid, List<Claim>> ClaimsByRole);

    public void AddRole(IdentityRole<Guid> role)
    {
        _roles[role.Id] = role;
        _claims.TryAdd(role.Id, []);
    }

    public void Dispose()
    {
    }

    public Task<IdentityResult> CreateAsync(IdentityRole<Guid> role, CancellationToken cancellationToken)
    {
        BeforeCreate?.Invoke(role);
        if (ThrowBeforeCreate)
        {
            throw new InvalidOperationException("Test-only role creation failure before persistence.");
        }

        if (FailCreate)
        {
            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "TestRoleCreateFailed",
                Description = "Test-only role creation failure."
            }));
        }

        _roles[role.Id] = role;
        _claims[role.Id] = AddClaimOnCreate
            ? [new Claim("test-claim", "present")]
            : [];

        AfterPersist?.Invoke(role);
        if (ThrowAfterCreate)
        {
            throw new InvalidOperationException("Test-only role creation failure after persistence.");
        }

        return Task.FromResult(IdentityResult.Success);
    }

    public Task<IdentityResult> UpdateAsync(IdentityRole<Guid> role, CancellationToken cancellationToken)
    {
        _roles[role.Id] = role;
        return Task.FromResult(IdentityResult.Success);
    }

    public Task<IdentityResult> DeleteAsync(IdentityRole<Guid> role, CancellationToken cancellationToken)
    {
        if (FailDelete)
        {
            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "TestRoleDeleteFailed",
                Description = "Test-only role deletion failure."
            }));
        }

        _roles.Remove(role.Id);
        _claims.Remove(role.Id);
        return Task.FromResult(IdentityResult.Success);
    }

    public Task<string> GetRoleIdAsync(IdentityRole<Guid> role, CancellationToken cancellationToken) =>
        Task.FromResult(role.Id.ToString("D"));

    public Task<string?> GetRoleNameAsync(IdentityRole<Guid> role, CancellationToken cancellationToken) =>
        Task.FromResult(role.Name);

    public Task SetRoleNameAsync(IdentityRole<Guid> role, string? roleName, CancellationToken cancellationToken)
    {
        role.Name = roleName;
        return Task.CompletedTask;
    }

    public Task<string?> GetNormalizedRoleNameAsync(IdentityRole<Guid> role, CancellationToken cancellationToken) =>
        Task.FromResult(role.NormalizedName);

    public Task SetNormalizedRoleNameAsync(IdentityRole<Guid> role, string? normalizedName, CancellationToken cancellationToken)
    {
        role.NormalizedName = normalizedName;
        return Task.CompletedTask;
    }

    public Task<IdentityRole<Guid>?> FindByIdAsync(string roleId, CancellationToken cancellationToken) =>
        Guid.TryParse(roleId, out var id) && _roles.TryGetValue(id, out var role)
            ? Task.FromResult<IdentityRole<Guid>?>(role)
            : Task.FromResult<IdentityRole<Guid>?>(null);

    public Task<IdentityRole<Guid>?> FindByNameAsync(string normalizedRoleName, CancellationToken cancellationToken) =>
        Task.FromResult(_roles.Values.FirstOrDefault(role =>
            string.Equals(role.NormalizedName, normalizedRoleName, StringComparison.Ordinal)));

    public Task<IList<Claim>> GetClaimsAsync(IdentityRole<Guid> role, CancellationToken cancellationToken) =>
        Task.FromResult<IList<Claim>>(_claims.TryGetValue(role.Id, out var claims)
            ? claims.ToList()
            : []);

    public Task AddClaimAsync(IdentityRole<Guid> role, Claim claim, CancellationToken cancellationToken)
    {
        if (!_claims.TryGetValue(role.Id, out var claims))
        {
            claims = [];
            _claims[role.Id] = claims;
        }

        claims.Add(claim);
        return Task.CompletedTask;
    }

    public Task RemoveClaimAsync(IdentityRole<Guid> role, Claim claim, CancellationToken cancellationToken)
    {
        if (_claims.TryGetValue(role.Id, out var claims))
        {
            claims.RemoveAll(existing => existing.Type == claim.Type && existing.Value == claim.Value);
        }

        return Task.CompletedTask;
    }
}
