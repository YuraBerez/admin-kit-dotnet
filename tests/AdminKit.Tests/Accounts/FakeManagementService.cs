using AdminKit.Accounts;
using AdminKit.Roles;

namespace AdminKit.Tests.Accounts;

/// <summary>An in-memory admin management service for the page tests. A test sets the rows and the next error.</summary>
internal sealed class FakeManagementService : IAdminManagementService
{
    public List<AdminSummary> Admins { get; } = [];

    public List<AdminInvitationSummary> Invitations { get; } = [];

    public Dictionary<Guid, AdminDetails> Details { get; } = [];

    public List<string> Calls { get; } = [];

    /// <summary>Thrown by the next write, then cleared.</summary>
    public Exception? NextError { get; set; }

    public string Token { get; } = "tok_" + new string('a', 39);

    public DateTimeOffset Expires { get; } = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public Task<AdminAccountList> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new AdminAccountList([.. Admins], [.. Invitations]));

    public Task<AdminDetails?> GetAsync(Guid adminId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Details.GetValueOrDefault(adminId));

    public Task DeactivateAsync(Guid adminId, int version, CancellationToken cancellationToken = default) => Write($"deactivate {adminId} v{version}");

    public Task ReactivateAsync(Guid adminId, int version, CancellationToken cancellationToken = default) => Write($"reactivate {adminId} v{version}");

    public Task DeleteAsync(Guid adminId, int version, CancellationToken cancellationToken = default) => Write($"delete {adminId} v{version}");

    public Task UnlockAsync(Guid adminId, int version, CancellationToken cancellationToken = default) => Write($"unlock {adminId} v{version}");

    public Task ResetMfaAsync(Guid adminId, int version, CancellationToken cancellationToken = default) => Write($"reset-mfa {adminId} v{version}");

    public Task SignOutEverywhereAsync(Guid adminId, int version, CancellationToken cancellationToken = default) => Write($"sign-out {adminId} v{version}");

    public async Task<AdminLinkToken> CreatePasswordResetAsync(Guid adminId, int version, CancellationToken cancellationToken = default)
    {
        await Write($"reset-link {adminId} v{version}");
        return new AdminLinkToken(Token, Expires);
    }

    public async Task<AdminLinkToken> InviteAsync(string email, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        await Write($"invite {email} [{string.Join(",", roleIds.Order())}]");
        return new AdminLinkToken(Token, Expires);
    }

    public Task RevokeInvitationAsync(Guid invitationId, CancellationToken cancellationToken = default) => Write($"revoke {invitationId}");

    private Task Write(string call)
    {
        if (NextError is { } error)
        {
            NextError = null;
            throw error;
        }

        Calls.Add(call);
        return Task.CompletedTask;
    }
}

/// <summary>An assignment service with a role list and a record of <see cref="SetRolesAsync"/>.</summary>
internal sealed class RecordingAssignmentService : IAdminRoleAssignmentService
{
    public List<AdminAssignableRole> Roles { get; } = [];

    public List<(Guid AdminId, IReadOnlySet<Guid> Roles)> Sets { get; } = [];

    public Exception? NextError { get; set; }

    public Task<IReadOnlyList<AdminAssignableRole>> ListAssignableAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AdminAssignableRole>>(Roles);

    public Task SetRolesAsync(Guid adminId, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        if (NextError is { } error)
        {
            NextError = null;
            throw error;
        }

        Sets.Add((adminId, roleIds));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Guid>> GetRolesAsync(Guid adminId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task EnsureCanAssignAsync(IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task EnsureInviterCanAssignAsync(Guid inviterId, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task EnsureNotLastSuperAdminAsync(Guid adminId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
