using Microsoft.AspNetCore.Identity;

namespace AdminKit.Identity.Tests.Infrastructure;

/// <summary>The users of the in-memory stores (one list per container).</summary>
public sealed class MemoryUsers
{
    public List<TestAppUser> Users { get; } = [];
}

/// <summary>An Identity user store in memory, without IQueryableUserStore, lockout or security stamps.</summary>
public class MemoryUserStore(MemoryUsers data) : IUserStore<TestAppUser>
{
    protected MemoryUsers Data { get; } = data;

    public Task<IdentityResult> CreateAsync(TestAppUser user, CancellationToken cancellationToken)
    {
        Data.Users.Add(user);
        return Task.FromResult(IdentityResult.Success);
    }

    public Task<IdentityResult> UpdateAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);

    public Task<IdentityResult> DeleteAsync(TestAppUser user, CancellationToken cancellationToken)
    {
        Data.Users.Remove(user);
        return Task.FromResult(IdentityResult.Success);
    }

    public Task<TestAppUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(Data.Users.FirstOrDefault(u => u.Id == userId));

    public Task<TestAppUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        Task.FromResult(Data.Users.FirstOrDefault(u => u.NormalizedUserName == normalizedUserName));

    public Task<string?> GetNormalizedUserNameAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(user.NormalizedUserName);

    public Task<string> GetUserIdAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(user.Id);

    public Task<string?> GetUserNameAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(user.UserName);

    public Task SetNormalizedUserNameAsync(TestAppUser user, string? normalizedName, CancellationToken cancellationToken)
    {
        user.NormalizedUserName = normalizedName;
        return Task.CompletedTask;
    }

    public Task SetUserNameAsync(TestAppUser user, string? userName, CancellationToken cancellationToken)
    {
        user.UserName = userName;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }
}

/// <summary>Queryable, without lockout and without security stamps.</summary>
public class QueryableMemoryUserStore(MemoryUsers data) : MemoryUserStore(data), IQueryableUserStore<TestAppUser>
{
    public IQueryable<TestAppUser> Users => Data.Users.AsQueryable();
}

/// <summary>Queryable with security stamps, without lockout.</summary>
public sealed class StampOnlyUserStore(MemoryUsers data) : QueryableMemoryUserStore(data), IUserSecurityStampStore<TestAppUser>
{
    public Task SetSecurityStampAsync(TestAppUser user, string stamp, CancellationToken cancellationToken)
    {
        user.SecurityStamp = stamp;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecurityStampAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(user.SecurityStamp);
}

/// <summary>Queryable with lockout, without security stamps.</summary>
public sealed class LockoutOnlyUserStore(MemoryUsers data) : QueryableMemoryUserStore(data), IUserLockoutStore<TestAppUser>
{
    public Task<DateTimeOffset?> GetLockoutEndDateAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(user.LockoutEnd);

    public Task SetLockoutEndDateAsync(TestAppUser user, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken)
    {
        user.LockoutEnd = lockoutEnd;
        return Task.CompletedTask;
    }

    public Task<int> IncrementAccessFailedCountAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(++user.AccessFailedCount);

    public Task ResetAccessFailedCountAsync(TestAppUser user, CancellationToken cancellationToken)
    {
        user.AccessFailedCount = 0;
        return Task.CompletedTask;
    }

    public Task<int> GetAccessFailedCountAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(user.AccessFailedCount);

    public Task<bool> GetLockoutEnabledAsync(TestAppUser user, CancellationToken cancellationToken) => Task.FromResult(user.LockoutEnabled);

    public Task SetLockoutEnabledAsync(TestAppUser user, bool enabled, CancellationToken cancellationToken)
    {
        user.LockoutEnabled = enabled;
        return Task.CompletedTask;
    }
}
