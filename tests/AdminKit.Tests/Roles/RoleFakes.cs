using AdminKit.Authorization;
using AdminKit.Roles;

namespace AdminKit.Tests.Roles;

/// <summary>An in-memory role service for the page tests. A test sets the rows and the next error.</summary>
internal sealed class FakeRoleService : IAdminRoleService
{
    public List<AdminRoleSummary> Summaries { get; } = [];

    public Dictionary<Guid, AdminRoleDetails> Details { get; } = [];

    public List<AdminPermissionDefinition> Grantable { get; } = [];

    /// <summary>Thrown by the next write, then cleared.</summary>
    public Exception? NextError { get; set; }

    public List<string> Calls { get; } = [];

    public (string Name, string? Description, IReadOnlySet<string> Permissions)? LastWrite { get; private set; }

    public Guid CreatedId { get; } = Guid.NewGuid();

    public Task<IReadOnlyList<AdminRoleSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AdminRoleSummary>>(Summaries);

    public Task<AdminRoleDetails?> GetAsync(Guid roleId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Details.GetValueOrDefault(roleId));

    public Task<IReadOnlyList<AdminPermissionDefinition>> GetGrantablePermissionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AdminPermissionDefinition>>(Grantable);

    public Task<Guid> CreateAsync(string name, string? description, IReadOnlySet<string> permissions, CancellationToken cancellationToken = default)
    {
        Write("create", name, description, permissions);
        return Task.FromResult(CreatedId);
    }

    public Task UpdateAsync(Guid roleId, int version, string name, string? description, IReadOnlySet<string> permissions, CancellationToken cancellationToken = default)
    {
        Write($"update {roleId} v{version}", name, description, permissions);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid roleId, int version, CancellationToken cancellationToken = default)
    {
        Write($"delete {roleId} v{version}", string.Empty, null, new HashSet<string>());
        return Task.CompletedTask;
    }

    public Task ConvertToCustomAsync(Guid roleId, int version, CancellationToken cancellationToken = default)
    {
        Write($"convert {roleId} v{version}", string.Empty, null, new HashSet<string>());
        return Task.CompletedTask;
    }

    private void Write(string call, string name, string? description, IReadOnlySet<string> permissions)
    {
        if (NextError is { } error)
        {
            NextError = null;
            throw error;
        }

        Calls.Add(call);
        LastWrite = (name, description, new HashSet<string>(permissions, StringComparer.Ordinal));
    }
}

/// <summary>An assignment service that only lists roles, for the role picker tests.</summary>
internal sealed class FakeAssignmentService : IAdminRoleAssignmentService
{
    public List<AdminAssignableRole> Roles { get; } = [];

    public Task<IReadOnlyList<AdminAssignableRole>> ListAssignableAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AdminAssignableRole>>(Roles);

    public Task<IReadOnlyList<Guid>> GetRolesAsync(Guid adminId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SetRolesAsync(Guid adminId, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task EnsureCanAssignAsync(IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task EnsureInviterCanAssignAsync(Guid inviterId, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task EnsureNotLastSuperAdminAsync(Guid adminId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
