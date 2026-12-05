using Microsoft.Extensions.DependencyInjection;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling;

/// <summary>The reads and writes of the subscriptions tab (docs/plans/subscriptions.md, sections 6 to 10).</summary>
internal sealed partial class BillingService
{
    /// <summary>The audit action of a manual grant.</summary>
    public const string GrantAuditAction = "billing.grants.create";

    /// <summary>The audit action of a revoke.</summary>
    public const string RevokeAuditAction = "billing.grants.revoke";

    /// <summary>
    /// The StoreBilling subject of a user: the mapped subject type of its user type and the user ID,
    /// unchanged. Null when the user type has no mapping.
    /// </summary>
    public EntitlementSubject? SubjectOf(AdminUserRef user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return settings.SubjectTypes.TryGetValue(user.UserType, out var type) ? new EntitlementSubject(type, user.UserId) : null;
    }

    /// <summary>The access of the user now (<c>billing.read</c>). Null when the user type has no mapping.</summary>
    public async Task<AccessView?> GetAccessAsync(AdminUserRef user, CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(BillingPermissions.Read, cancellationToken).ConfigureAwait(false);
        if (SubjectOf(user) is not { } subject)
        {
            return null;
        }

        var set = await CallAsync(
            "access.read",
            user,
            (provider, ct) => provider.GetRequiredService<IEntitlementService>().GetAccessAsync(subject, time.GetUtcNow(), ct),
            cancellationToken).ConfigureAwait(false);
        return new AccessView(
            [.. set.Entitlements.Select(e => new AccessRow(e.Key, e.EndsAt, e.StoreSources.Count > 0, e.ManualSources.Count > 0))],
            [.. set.Features.Order(StringComparer.Ordinal)],
            [.. set.UnknownEntitlementKeys.Order(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// One page of the store purchases of the user (<c>billing.read</c>), 25 rows. The rows have no
    /// account token, and a Google Play key is masked. Null when the user type has no mapping.
    /// </summary>
    public async Task<BillingPage<StoreGrantRow>?> ListStoreGrantsAsync(AdminUserRef user, int pageIndex, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        await access.EnsurePermissionAsync(BillingPermissions.Read, cancellationToken).ConfigureAwait(false);
        if (SubjectOf(user) is not { } subject)
        {
            return null;
        }

        var rows = await CallAsync(
            "store_grants.read",
            user,
            (provider, ct) => provider.GetRequiredService<IEntitlementStore>().ListStoreGrantsAsync(subject, pageIndex * GrantInput.PageSize, GrantInput.PageSize + 1, ct),
            cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        return new BillingPage<StoreGrantRow>([.. rows.Take(GrantInput.PageSize).Select(g => StoreGrantRow.From(g, now))], pageIndex, rows.Count > GrantInput.PageSize);
    }

    /// <summary>One page of the manual grants of the user (<c>billing.read</c>), 25 rows. Null when the user type has no mapping.</summary>
    public async Task<BillingPage<ManualGrantRow>?> ListManualGrantsAsync(AdminUserRef user, int pageIndex, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        await access.EnsurePermissionAsync(BillingPermissions.Read, cancellationToken).ConfigureAwait(false);
        if (SubjectOf(user) is not { } subject)
        {
            return null;
        }

        var rows = await CallAsync(
            "manual_grants.read",
            user,
            (provider, ct) => provider.GetRequiredService<IEntitlementStore>().ListManualGrantsAsync(subject, pageIndex * GrantInput.PageSize, GrantInput.PageSize + 1, ct),
            cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        return new BillingPage<ManualGrantRow>([.. rows.Take(GrantInput.PageSize).Select(g => ManualGrantRow.From(g, now))], pageIndex, rows.Count > GrantInput.PageSize);
    }

    /// <summary>
    /// Gives the user an entitlement by hand (<c>billing.read</c> and <c>billing.grant</c>). The
    /// input is checked first: invalid input throws <see cref="ArgumentException"/> and writes no
    /// audit entry, and a user type without a mapping is <see cref="GrantWriteStatus.NotFound"/>
    /// without an SDK call. The audited operation (<c>billing.grants.create</c>, target the user)
    /// calls <see cref="IEntitlementService.GrantAsync"/>; its refusal (for example a parallel
    /// catalog change removed the entitlement) is <see cref="GrantWriteStatus.Invalid"/>.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="entitlement">The entitlement key.</param>
    /// <param name="startsAt">The start; null: now. Not in the past by more than one minute.</param>
    /// <param name="endsAt">The end; null: no end. After the start.</param>
    /// <param name="reason">The reason: 1 to 500 characters after trim.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public async Task<GrantWriteResult> GrantAsync(AdminUserRef user, string entitlement, DateTimeOffset? startsAt, DateTimeOffset? endsAt, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (GrantInput.CheckGrant(entitlement, startsAt, endsAt, reason, time.GetUtcNow()) is { } error)
        {
            throw new ArgumentException($"The grant is not valid: {error}.", nameof(entitlement));
        }

        if (SubjectOf(user) is not { } subject)
        {
            return new GrantWriteResult(GrantWriteStatus.NotFound);
        }

        await EnsureWriteAsync(cancellationToken).ConfigureAwait(false);
        var request = new ManualGrantRequest(subject, entitlement, reason.Trim(), GrantInput.Actor(context)) { StartsAt = startsAt, EndsAt = endsAt };
        var entry = new AdminAuditEntry(
            GrantAuditAction,
            user.UserType,
            user.UserId,
            After: new { entitlement, startsAt, endsAt },
            Reason: request.Reason);

        return await CallAsync(
            "grants.create",
            user,
            (provider, ct) => CreateAsync(provider.GetRequiredService<IEntitlementService>(), request, ct),
            (run, ct) => audit.WriteAroundAsync(
                entry,
                run,
                r => r.Status == GrantWriteStatus.Done
                    ? AdminAuditResult.Succeeded(new { grantId = r.Grant!.Id, entitlement = r.Grant.EntitlementKey, startsAt = r.Grant.StartsAt, endsAt = r.Grant.EndsAt })
                    : AdminAuditResult.Failed("invalid"),
                ct),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes a manual grant of the user (<c>billing.read</c> and <c>billing.grant</c>). The
    /// reason is checked first (1 to 500 characters after trim; no audit entry when invalid). The
    /// audited operation (<c>billing.grants.revoke</c>, target the user) first looks for the grant
    /// among the user's own grants (StoreBilling revokes by ID only, gap G2): not there is
    /// <see cref="GrantWriteStatus.NotFound"/> without an SDK write; already revoked is
    /// <see cref="GrantWriteStatus.Conflict"/>.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="grantId">The grant ID.</param>
    /// <param name="reason">The reason: 1 to 500 characters after trim.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public async Task<GrantWriteResult> RevokeAsync(AdminUserRef user, Guid grantId, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (GrantInput.CheckReason(reason) is not null)
        {
            throw new ArgumentException("The revoke reason must have 1 to 500 characters.", nameof(reason));
        }

        if (SubjectOf(user) is not { } subject)
        {
            return new GrantWriteResult(GrantWriteStatus.NotFound);
        }

        await EnsureWriteAsync(cancellationToken).ConfigureAwait(false);
        var trimmed = reason.Trim();
        var revokedBy = GrantInput.Actor(context);
        var entry = new AdminAuditEntry(
            RevokeAuditAction,
            user.UserType,
            user.UserId,
            Before: new { grantId },
            Reason: trimmed);

        return await CallAsync(
            "grants.revoke",
            user,
            (provider, ct) => RevokeOwnAsync(provider, subject, grantId, revokedBy, trimmed, ct),
            (run, ct) => audit.WriteAroundAsync(
                entry,
                run,
                r => r.Status switch
                {
                    GrantWriteStatus.Done => AdminAuditResult.Succeeded(new { entitlement = r.Grant!.EntitlementKey, endsAt = r.Grant.EndsAt, revoked = true }),
                    GrantWriteStatus.NotFound => AdminAuditResult.Failed("not_found"),
                    GrantWriteStatus.Conflict => AdminAuditResult.Failed("conflict"),
                    _ => AdminAuditResult.Failed("invalid"),
                },
                ct),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A short unit, so the check reads the database and not the cache (a revoke of a role after the page rendered denies the write).</summary>
    private Task<bool> EnsureWriteAsync(CancellationToken cancellationToken) => unitOfWork.ExecuteAsync(
        async ct =>
        {
            await access.EnsurePermissionAsync(BillingPermissions.Read, ct).ConfigureAwait(false);
            await access.EnsurePermissionAsync(BillingPermissions.Grant, ct).ConfigureAwait(false);
            return true;
        },
        cancellationToken);

    private static async Task<GrantWriteResult> CreateAsync(IEntitlementService entitlements, ManualGrantRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return new GrantWriteResult(GrantWriteStatus.Done, await entitlements.GrantAsync(request, cancellationToken).ConfigureAwait(false));
        }
        catch (ArgumentException)
        {
            // The input passed the checks above, so the SDK refused the entitlement: a parallel catalog change removed it.
            return new GrantWriteResult(GrantWriteStatus.Invalid);
        }
    }

    private static async Task<GrantWriteResult> RevokeOwnAsync(IServiceProvider provider, EntitlementSubject subject, Guid grantId, string revokedBy, string reason, CancellationToken cancellationToken)
    {
        var store = provider.GetRequiredService<IEntitlementStore>();
        ManualGrant? grant = null;
        for (var page = 0; page < GrantInput.LookupPages && grant is null; page++)
        {
            var rows = await store.ListManualGrantsAsync(subject, page * GrantInput.LookupPageSize, GrantInput.LookupPageSize, cancellationToken).ConfigureAwait(false);
            grant = rows.FirstOrDefault(g => g.Id == grantId);
            if (rows.Count < GrantInput.LookupPageSize)
            {
                break;
            }
        }

        if (grant is null)
        {
            return new GrantWriteResult(GrantWriteStatus.NotFound);
        }

        if (grant.RevokedAt is not null)
        {
            return new GrantWriteResult(GrantWriteStatus.Conflict, grant);
        }

        var revoked = await provider.GetRequiredService<IEntitlementService>().RevokeGrantAsync(grantId, revokedBy, reason, cancellationToken).ConfigureAwait(false);
        return new GrantWriteResult(revoked ? GrantWriteStatus.Done : GrantWriteStatus.Conflict, grant);
    }
}
