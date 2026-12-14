using AdminKit.Actors;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Roles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Accounts;

/// <summary>The state of an admin account in the list and the detail page.</summary>
internal enum AdminAccountStatus
{
    Active = 0,

    /// <summary>Active, but the sign-in is locked until the lockout ends.</summary>
    Locked = 1,

    Deactivated = 2,
}

/// <summary>A row of the admins list.</summary>
internal sealed record AdminSummary(Guid Id, string Email, string DisplayName, IReadOnlyList<string> Roles, bool MfaEnabled, AdminAccountStatus Status, DateTimeOffset? LastSignInAt);

/// <summary>An invitation that is not accepted and not revoked. <see cref="Expired"/> ones can still be revoked.</summary>
internal sealed record AdminInvitationSummary(Guid Id, string Email, IReadOnlyList<string> Roles, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, bool Expired);

/// <summary>The admins list and the open invitations.</summary>
internal sealed record AdminAccountList(IReadOnlyList<AdminSummary> Admins, IReadOnlyList<AdminInvitationSummary> Invitations);

/// <summary>One admin for the detail page. <see cref="Version"/> goes back with every action (A6).</summary>
internal sealed record AdminDetails(
    Guid Id,
    string Email,
    string DisplayName,
    IReadOnlyList<Guid> RoleIds,
    bool MfaEnabled,
    AdminAccountStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt,
    int Version,
    bool IsSelf);

/// <summary>A one-time link token, shown once, and its expiry. Only its SHA-256 is stored.</summary>
internal sealed record AdminLinkToken(string Token, DateTimeOffset ExpiresAt);

/// <summary>
/// Admin management for the <c>/admins</c> pages. Every method needs <c>admins.manage</c> (a
/// sensitive permission, so an MFA session) and runs in one unit of work with its audit entry.
/// </summary>
internal interface IAdminManagementService
{
    Task<AdminAccountList> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>The admin, or null when there is none with the ID.</summary>
    Task<AdminDetails?> GetAsync(Guid adminId, CancellationToken cancellationToken = default);

    /// <summary>A1, A2, A4: not the own account, not the last active SuperAdmin; ends the sessions.</summary>
    Task DeactivateAsync(Guid adminId, int version, CancellationToken cancellationToken = default);

    /// <summary>A4: active again, lockout cleared, stamp renewed.</summary>
    Task ReactivateAsync(Guid adminId, int version, CancellationToken cancellationToken = default);

    /// <summary>A1, A2, A5: deletes the row; recovery codes, tokens and roles go with it.</summary>
    Task DeleteAsync(Guid adminId, int version, CancellationToken cancellationToken = default);

    /// <summary>Clears the lockout. The sessions stay.</summary>
    Task UnlockAsync(Guid adminId, int version, CancellationToken cancellationToken = default);

    /// <summary>Removes the authenticator and the recovery codes and ends the sessions; the next sign-in enrolls again.</summary>
    Task ResetMfaAsync(Guid adminId, int version, CancellationToken cancellationToken = default);

    /// <summary>Ends every session of the admin (new security stamp).</summary>
    Task SignOutEverywhereAsync(Guid adminId, int version, CancellationToken cancellationToken = default);

    /// <summary>
    /// A one-time password reset link token: earlier open reset tokens of the admin stop working,
    /// and the sessions of the admin end now. MFA stays.
    /// </summary>
    Task<AdminLinkToken> CreatePasswordResetAsync(Guid adminId, int version, CancellationToken cancellationToken = default);

    /// <summary>
    /// A one-time invitation token for <paramref name="email"/> with the roles (the caller must be
    /// allowed to give them, E1, E6, E8). An open invitation for the same email is revoked.
    /// </summary>
    Task<AdminLinkToken> InviteAsync(string email, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default);

    Task RevokeInvitationAsync(Guid invitationId, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
internal sealed class AdminManagementService(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    AdminRoleAccess access,
    IAdminRoleAssignmentService assignments,
    IAdminSecurityStamp stamps,
    IAdminAuditLog audit,
    AdminPermissionCache cache,
    AdminActorNameCache actorNames,
    IOptions<AdminKitOptions> options,
    TimeProvider time) : IAdminManagementService
{
    private const string Permission = AdminKitPermissions.AdminsManage;

    public Task<AdminAccountList> ListAsync(CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var now = time.GetUtcNow();
                var roleNames = await context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct).ConfigureAwait(false);
                var assigned = (await context.RoleAssignments.AsNoTracking().Select(a => new { a.AdminId, a.RoleId }).ToListAsync(ct).ConfigureAwait(false))
                    .ToLookup(a => a.AdminId, a => roleNames.GetValueOrDefault(a.RoleId, a.RoleId.ToString()));
                var admins = await context.Admins.AsNoTracking()
                    .Select(a => new { a.Id, a.Email, a.DisplayName, a.MfaEnabled, a.IsActive, a.LockoutEnd, a.LastSignInAt })
                    .ToListAsync(ct).ConfigureAwait(false);
                var invitations = await context.Invitations.AsNoTracking()
                    .Where(i => i.AcceptedAt == null && i.RevokedAt == null)
                    .ToListAsync(ct).ConfigureAwait(false);
                return new AdminAccountList(
                    [.. admins
                        .Select(a => new AdminSummary(a.Id, a.Email, a.DisplayName, [.. assigned[a.Id].Order(StringComparer.OrdinalIgnoreCase)], a.MfaEnabled, StatusOf(a.IsActive, a.LockoutEnd, now), a.LastSignInAt))
                        .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase)],
                    [.. invitations
                        .OrderBy(i => i.CreatedAt)
                        .Select(i => new AdminInvitationSummary(i.Id, i.Email, [.. i.RoleIds.Select(r => roleNames.GetValueOrDefault(r, r.ToString())).Order(StringComparer.OrdinalIgnoreCase)], i.CreatedAt, i.ExpiresAt, i.ExpiresAt <= now))]);
            }
        }, cancellationToken);

    public Task<AdminDetails?> GetAsync(Guid adminId, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var admin = await context.Admins.AsNoTracking().SingleOrDefaultAsync(a => a.Id == adminId, ct).ConfigureAwait(false);
                if (admin is null)
                {
                    return null;
                }

                var roles = await context.RoleAssignments.AsNoTracking().Where(a => a.AdminId == adminId).Select(a => a.RoleId).ToListAsync(ct).ConfigureAwait(false);
                return new AdminDetails(admin.Id, admin.Email, admin.DisplayName, roles, admin.MfaEnabled, StatusOf(admin.IsActive, admin.LockoutEnd, time.GetUtcNow()),
                    admin.CreatedAt, admin.LastSignInAt, admin.Version, admin.Id == caller.Id);
            }
        }, cancellationToken);

    public Task DeactivateAsync(Guid adminId, int version, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        return ChangeAsync(adminId, version, "admins.deactivate", Rules.NotSelf | Rules.NotLastSuperAdmin | Rules.RenewStamp, (c, ct) =>
            Versioned(c, adminId, version).ExecuteUpdateAsync(
                s => s.SetProperty(a => a.IsActive, false).SetProperty(a => a.DeactivatedAt, now).SetProperty(a => a.Version, a => a.Version + 1), ct),
            cancellationToken);
    }

    public Task ReactivateAsync(Guid adminId, int version, CancellationToken cancellationToken = default) =>
        ChangeAsync(adminId, version, "admins.reactivate", Rules.RenewStamp, (c, ct) =>
            Versioned(c, adminId, version).ExecuteUpdateAsync(
                s => s.SetProperty(a => a.IsActive, true)
                    .SetProperty(a => a.DeactivatedAt, (DateTimeOffset?)null)
                    .SetProperty(a => a.AccessFailedCount, 0)
                    .SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null)
                    .SetProperty(a => a.Version, a => a.Version + 1),
                ct),
            cancellationToken);

    public Task DeleteAsync(Guid adminId, int version, CancellationToken cancellationToken = default) =>
        ChangeAsync(adminId, version, "admins.delete", Rules.NotSelf | Rules.NotLastSuperAdmin, (c, ct) => Versioned(c, adminId, version).ExecuteDeleteAsync(ct), cancellationToken);

    public Task UnlockAsync(Guid adminId, int version, CancellationToken cancellationToken = default) =>
        ChangeAsync(adminId, version, "admins.unlock", Rules.None, (c, ct) =>
            Versioned(c, adminId, version).ExecuteUpdateAsync(
                s => s.SetProperty(a => a.AccessFailedCount, 0).SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null).SetProperty(a => a.Version, a => a.Version + 1), ct),
            cancellationToken);

    public Task ResetMfaAsync(Guid adminId, int version, CancellationToken cancellationToken = default) =>
        ChangeAsync(adminId, version, "admins.mfa.reset", Rules.RenewStamp, async (c, ct) =>
        {
            var rows = await Versioned(c, adminId, version).ExecuteUpdateAsync(
                s => s.SetProperty(a => a.TotpSecret, (byte[]?)null)
                    .SetProperty(a => a.TotpPendingSecret, (byte[]?)null)
                    .SetProperty(a => a.TotpLastTimeStep, (long?)null)
                    .SetProperty(a => a.MfaEnabled, false)
                    .SetProperty(a => a.Version, a => a.Version + 1),
                ct).ConfigureAwait(false);
            if (rows == 1)
            {
                await c.RecoveryCodes.Where(r => r.AdminId == adminId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            }

            return rows;
        }, cancellationToken);

    public Task SignOutEverywhereAsync(Guid adminId, int version, CancellationToken cancellationToken = default) =>
        ChangeAsync(adminId, version, "admins.sign_out_everywhere", Rules.RenewStamp, (c, ct) =>
            Versioned(c, adminId, version).ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version + 1), ct),
            cancellationToken);

    public async Task<AdminLinkToken> CreatePasswordResetAsync(Guid adminId, int version, CancellationToken cancellationToken = default)
    {
        var (token, hash) = AdminSecrets.CreateToken();
        var now = time.GetUtcNow();
        var expiresAt = now + options.Value.Invitations.PasswordResetLifetime;
        await ChangeAsync(adminId, version, "admins.password.reset_link", Rules.RenewStamp, async (c, ct) =>
        {
            var rows = await Versioned(c, adminId, version).ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version + 1), ct).ConfigureAwait(false);
            if (rows != 1)
            {
                return rows;
            }

            // Only the newest link works.
            await c.Tokens.Where(t => t.AdminId == adminId && t.Purpose == AdminToken.PasswordResetPurpose && t.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct).ConfigureAwait(false);
            c.Tokens.Add(new AdminToken
            {
                Id = Guid.CreateVersion7(now),
                Purpose = AdminToken.PasswordResetPurpose,
                AdminId = adminId,
                TokenHash = hash,
                CreatedAt = now,
                CreatedBy = access.Actor.Id,
                ExpiresAt = expiresAt,
            });
            await c.SaveChangesAsync(ct).ConfigureAwait(false);
            return rows;
        }, cancellationToken).ConfigureAwait(false);
        return new AdminLinkToken(token, expiresAt);
    }

    public async Task<AdminLinkToken> InviteAsync(string email, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        var address = email?.Trim() ?? string.Empty;
        var (token, hash) = AdminSecrets.CreateToken();
        var now = time.GetUtcNow();
        var expiresAt = now + options.Value.Invitations.Lifetime;
        try
        {
            await unitOfWork.ExecuteAsync(async ct =>
            {
                var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);   // E1
                if (!AdminEmail.IsValid(address))
                {
                    throw new AdminAccountException(AdminAccountError.EmailInvalid, "The email is not a valid address.");
                }

                await assignments.EnsureCanAssignAsync(roleIds, ct).ConfigureAwait(false);          // E6, E8
                var normalized = AdminEmail.Normalize(address);
                var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    if (await context.Admins.AnyAsync(a => a.NormalizedEmail == normalized, ct).ConfigureAwait(false))
                    {
                        throw new AdminAccountException(AdminAccountError.EmailTaken, "An admin with this email exists.");
                    }

                    // A new invitation replaces the open one for the same email.
                    await context.Invitations.Where(i => i.NormalizedEmail == normalized && i.AcceptedAt == null && i.RevokedAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(i => i.RevokedAt, now).SetProperty(i => i.RevokedBy, access.Actor.Id), ct).ConfigureAwait(false);
                    var id = Guid.CreateVersion7(now);
                    context.Invitations.Add(new AdminInvitation
                    {
                        Id = id,
                        Email = address,
                        NormalizedEmail = normalized,
                        RoleIds = [.. roleIds.Order()],
                        TokenHash = hash,
                        CreatedAt = now,
                        ExpiresAt = expiresAt,
                        CreatedBy = caller.Id,
                    });
                    await context.SaveChangesAsync(ct).ConfigureAwait(false);
                    await audit.WriteAsync(new AdminAuditEntry("admins.invite.create", "invitation", id.ToString(), After: new { email = address, roles = roleIds.Order().ToList() }), ct).ConfigureAwait(false);
                }

                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (AdminDbErrors.Classify(ex) == AdminDbError.Unique)
        {
            // A parallel invitation for the same email.
            throw new AdminAccountException(AdminAccountError.Concurrency, "Another invitation for this email was created at the same time.", ex);
        }

        return new AdminLinkToken(token, expiresAt);
    }

    public Task RevokeInvitationAsync(Guid invitationId, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);
            var now = time.GetUtcNow();
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var rows = await context.Invitations.Where(i => i.Id == invitationId && i.AcceptedAt == null && i.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.RevokedAt, now).SetProperty(i => i.RevokedBy, access.Actor.Id), ct).ConfigureAwait(false);
                if (rows != 1)
                {
                    throw new AdminAccountException(AdminAccountError.InvitationNotFound, "The invitation is not open.");
                }

                await audit.WriteAsync(new AdminAuditEntry("admins.invite.revoke", "invitation", invitationId.ToString()), ct).ConfigureAwait(false);
                return true;
            }
        }, cancellationToken);

    internal static AdminAccountStatus StatusOf(bool isActive, DateTimeOffset? lockoutEnd, DateTimeOffset now) =>
        !isActive ? AdminAccountStatus.Deactivated
            : lockoutEnd is { } end && end > now ? AdminAccountStatus.Locked
            : AdminAccountStatus.Active;

    private static IQueryable<AdminAccount> Versioned(AdminKitDbContext context, Guid adminId, int version) =>
        context.Admins.Where(a => a.Id == adminId && a.Version == version);

    // One action on another admin: the caller check (E1), A2, A3 (E7), A1 (E9, the SuperAdmin row
    // lock before any write to the admin row), the versioned write (A6), the stamp and the audit
    // entry, all in one unit.
    private Task<bool> ChangeAsync(Guid adminId, int version, string action, Rules rules, Func<AdminKitDbContext, CancellationToken, Task<int>> write, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);
            if (rules.HasFlag(Rules.NotSelf) && caller.Id == adminId)
            {
                throw new AdminAccountException(AdminAccountError.Self, "An admin cannot deactivate or delete the own account.");
            }

            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                if (!await context.Admins.AnyAsync(a => a.Id == adminId, ct).ConfigureAwait(false))
                {
                    throw new AdminAccountException(AdminAccountError.NotFound, "The admin does not exist.");
                }

                access.EnsureSubset(await access.SetOfAdminAsync(adminId, ct).ConfigureAwait(false), caller.Set, "A3");
                if (rules.HasFlag(Rules.NotLastSuperAdmin))
                {
                    try
                    {
                        await assignments.EnsureNotLastSuperAdminAsync(adminId, ct).ConfigureAwait(false);
                    }
                    catch (AdminRoleException ex) when (ex.Error == AdminRoleError.LastSuperAdmin)
                    {
                        throw new AdminAccountException(AdminAccountError.LastSuperAdmin, ex.Message, ex);
                    }
                }

                if (await write(context, ct).ConfigureAwait(false) != 1)
                {
                    throw new AdminAccountException(AdminAccountError.Concurrency, "The admin was changed by another admin.");
                }

                if (rules.HasFlag(Rules.RenewStamp))
                {
                    await stamps.RenewAsync(adminId, ct).ConfigureAwait(false);
                }

                await audit.WriteAsync(new AdminAuditEntry(action, "admin", adminId.ToString()), ct).ConfigureAwait(false);
                access.Forget(adminId);
                cache.InvalidateAfterCommit(unitOfWork);
                actorNames.EvictAfterCommit(unitOfWork, adminId);
                return true;
            }
        }, cancellationToken);

    [Flags]
    private enum Rules
    {
        None = 0,
        NotSelf = 1,
        NotLastSuperAdmin = 2,
        RenewStamp = 4,
    }
}
