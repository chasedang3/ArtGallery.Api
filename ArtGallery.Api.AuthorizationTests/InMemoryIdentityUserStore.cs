using ArtGallery.Api.Entities;
using Microsoft.AspNetCore.Identity;

namespace ArtGallery.Api.AuthorizationTests;

public sealed class InMemoryIdentityUserStore :
    IUserPasswordStore<ApplicationUser>,
    IUserEmailStore<ApplicationUser>,
    IUserLockoutStore<ApplicationUser>,
    IUserRoleStore<ApplicationUser>
{
    private readonly Dictionary<Guid, ApplicationUser> _users = new();
    private readonly Dictionary<Guid, Dictionary<string, string>> _rolesByUser = new();
    private readonly Dictionary<string, string> _roleNames = new(StringComparer.Ordinal);
    private readonly IPasswordHasher<ApplicationUser> _passwordHasher;
    private readonly ILookupNormalizer _normalizer;

    public InMemoryIdentityUserStore(
        IPasswordHasher<ApplicationUser> passwordHasher,
        ILookupNormalizer normalizer)
    {
        _passwordHasher = passwordHasher;
        _normalizer = normalizer;
    }

    public ApplicationUser AddUser(string email, string password, params string[] roles)
        => AddUser(Guid.NewGuid(), email, password, roles);

    public ApplicationUser AddUser(Guid id, string email, string password, params string[] roles)
    {
        var user = new ApplicationUser
        {
            Id = id,
            UserName = email,
            NormalizedUserName = _normalizer.NormalizeName(email),
            Email = email,
            NormalizedEmail = _normalizer.NormalizeEmail(email),
            EmailConfirmed = true,
            LockoutEnabled = true
        };
        user.PasswordHash = _passwordHasher.HashPassword(user, password);
        _users[user.Id] = user;
        _rolesByUser[user.Id] = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var role in roles)
        {
            var normalizedRole = _normalizer.NormalizeName(role)!;
            _roleNames[normalizedRole] = role;
            _rolesByUser[user.Id][normalizedRole] = role;
        }

        return user;
    }

    public ApplicationUser? FindByEmail(string email)
    {
        var normalizedEmail = _normalizer.NormalizeEmail(email);
        return _users.Values.FirstOrDefault(user =>
            string.Equals(user.NormalizedEmail, normalizedEmail, StringComparison.Ordinal));
    }

    public bool ThrowOnFindById { get; set; }

    public bool FailRoleAssignment { get; set; }

    public bool FailCreate { get; set; }

    public string? FailCreateForEmail { get; set; }

    public bool FailDelete { get; set; }

    internal Snapshot CaptureSnapshot() => new(
        _users.Keys.ToHashSet(),
        _rolesByUser.ToDictionary(
            pair => pair.Key,
            pair => new Dictionary<string, string>(pair.Value, StringComparer.Ordinal)));

    internal void RestoreSnapshot(Snapshot snapshot)
    {
        foreach (var userId in _users.Keys.Except(snapshot.UserIds).ToArray())
        {
            _users.Remove(userId);
        }

        _rolesByUser.Clear();
        foreach (var pair in snapshot.RolesByUser)
        {
            _rolesByUser[pair.Key] = new Dictionary<string, string>(pair.Value, StringComparer.Ordinal);
        }
    }

    internal sealed record Snapshot(
        HashSet<Guid> UserIds,
        Dictionary<Guid, Dictionary<string, string>> RolesByUser);

    public void Dispose()
    {
    }

    public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Id.ToString("D"));

    public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.UserName);

    public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken cancellationToken)
    {
        user.UserName = userName;
        return Task.CompletedTask;
    }

    public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.NormalizedUserName);

    public Task SetNormalizedUserNameAsync(ApplicationUser user, string? normalizedName, CancellationToken cancellationToken)
    {
        user.NormalizedUserName = normalizedName;
        return Task.CompletedTask;
    }

    public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        if (string.Equals(user.Email, FailCreateForEmail, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "TestUserCreateFailedForEmail",
                Description = "Test-only targeted user creation failure."
            }));
        }

        if (FailCreate)
        {
            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "TestUserCreateFailed",
                Description = "Test-only user creation failure."
            }));
        }

        _users[user.Id] = user;
        _rolesByUser.TryAdd(user.Id, new Dictionary<string, string>(StringComparer.Ordinal));
        return Task.FromResult(IdentityResult.Success);
    }

    public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        _users[user.Id] = user;
        return Task.FromResult(IdentityResult.Success);
    }

    public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        if (FailDelete)
        {
            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "TestUserDeleteFailed",
                Description = "Test-only user deletion failure."
            }));
        }

        _users.Remove(user.Id);
        _rolesByUser.Remove(user.Id);
        return Task.FromResult(IdentityResult.Success);
    }

    public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken)
    {
        if (ThrowOnFindById)
        {
            throw new InvalidOperationException("Test-only Identity lookup failure.");
        }

        return Guid.TryParse(userId, out var id) && _users.TryGetValue(id, out var user)
            ? Task.FromResult<ApplicationUser?>(user)
            : Task.FromResult<ApplicationUser?>(null);
    }

    public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        Task.FromResult(_users.Values.FirstOrDefault(user =>
            string.Equals(user.NormalizedUserName, normalizedUserName, StringComparison.Ordinal)));

    public Task SetPasswordHashAsync(ApplicationUser user, string? passwordHash, CancellationToken cancellationToken)
    {
        user.PasswordHash = passwordHash;
        return Task.CompletedTask;
    }

    public Task<string?> GetPasswordHashAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.PasswordHash);

    public Task<bool> HasPasswordAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(!string.IsNullOrEmpty(user.PasswordHash));

    public Task SetEmailAsync(ApplicationUser user, string? email, CancellationToken cancellationToken)
    {
        user.Email = email;
        return Task.CompletedTask;
    }

    public Task<string?> GetEmailAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Email);

    public Task<bool> GetEmailConfirmedAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.EmailConfirmed);

    public Task SetEmailConfirmedAsync(ApplicationUser user, bool confirmed, CancellationToken cancellationToken)
    {
        user.EmailConfirmed = confirmed;
        return Task.CompletedTask;
    }

    public Task<ApplicationUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        Task.FromResult(_users.Values.FirstOrDefault(user =>
            string.Equals(user.NormalizedEmail, normalizedEmail, StringComparison.Ordinal)));

    public Task<string?> GetNormalizedEmailAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.NormalizedEmail);

    public Task SetNormalizedEmailAsync(ApplicationUser user, string? normalizedEmail, CancellationToken cancellationToken)
    {
        user.NormalizedEmail = normalizedEmail;
        return Task.CompletedTask;
    }

    public bool SupportsUserEmail => true;

    public Task<DateTimeOffset?> GetLockoutEndDateAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.LockoutEnd);

    public Task SetLockoutEndDateAsync(ApplicationUser user, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken)
    {
        user.LockoutEnd = lockoutEnd;
        return Task.CompletedTask;
    }

    public Task<int> IncrementAccessFailedCountAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        user.AccessFailedCount++;
        return Task.FromResult(user.AccessFailedCount);
    }

    public Task ResetAccessFailedCountAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        user.AccessFailedCount = 0;
        return Task.CompletedTask;
    }

    public Task<int> GetAccessFailedCountAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.AccessFailedCount);

    public Task<bool> GetLockoutEnabledAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.LockoutEnabled);

    public Task SetLockoutEnabledAsync(ApplicationUser user, bool enabled, CancellationToken cancellationToken)
    {
        user.LockoutEnabled = enabled;
        return Task.CompletedTask;
    }

    public bool SupportsUserLockout => true;

    public Task AddToRoleAsync(ApplicationUser user, string normalizedRoleName, CancellationToken cancellationToken)
    {
        if (FailRoleAssignment)
        {
            throw new InvalidOperationException("Test-only role assignment failure.");
        }

        _roleNames.TryAdd(normalizedRoleName, normalizedRoleName);
        _rolesByUser[user.Id][normalizedRoleName] = _roleNames[normalizedRoleName];
        return Task.CompletedTask;
    }

    public Task RemoveFromRoleAsync(ApplicationUser user, string normalizedRoleName, CancellationToken cancellationToken)
    {
        _rolesByUser[user.Id].Remove(normalizedRoleName);
        return Task.CompletedTask;
    }

    public Task<IList<string>> GetRolesAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult<IList<string>>(_rolesByUser[user.Id].Values.ToList());

    public Task<bool> IsInRoleAsync(ApplicationUser user, string normalizedRoleName, CancellationToken cancellationToken) =>
        Task.FromResult(_rolesByUser[user.Id].ContainsKey(normalizedRoleName));

    public Task<IList<ApplicationUser>> GetUsersInRoleAsync(string normalizedRoleName, CancellationToken cancellationToken) =>
        Task.FromResult<IList<ApplicationUser>>(_users.Values
            .Where(user => _rolesByUser[user.Id].ContainsKey(normalizedRoleName))
            .ToList());

    public bool SupportsUserRole => true;
}
