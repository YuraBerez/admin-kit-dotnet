namespace AdminKit.Challenges;

/// <summary>
/// The only path from the admin pages to the program store. Every method checks its permission first,
/// takes the actor from the admin context and writes an audit entry around the change. A refused
/// change is a <see cref="ChallengeException"/> that the page shows; it never reaches the error boundary.
/// </summary>
internal sealed class ChallengeService(IAdminAuthorization access, IAdminContext context, IAdminAuditLog audit, IChallengeStore store)
{
    /// <summary>Whether the admin may edit, publish and unpublish (<c>adminkit_challenges.manage</c>).</summary>
    public Task<bool> CanManageAsync(CancellationToken cancellationToken) =>
        access.HasPermissionAsync(ChallengePermissions.Manage, cancellationToken);

    /// <summary>Lists the programs (<c>adminkit_challenges.view</c>).</summary>
    public async Task<IReadOnlyList<ChallengeSummary>> ListAsync(CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(ChallengePermissions.View, cancellationToken).ConfigureAwait(false);
        return await store.ListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a program with its draft days (<c>adminkit_challenges.view</c>).</summary>
    public async Task<ChallengeDraft?> GetDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(ChallengePermissions.View, cancellationToken).ConfigureAwait(false);
        return await store.GetDraftAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates an empty draft program (<c>adminkit_challenges.manage</c>).</summary>
    public async Task<ChallengeSummary> CreateAsync(string key, string title, string defaultLocale, CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(ChallengePermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_challenges.create", "challenge_program", null, After: new { key, title, defaultLocale });
        return await audit.WriteAroundAsync(
            entry,
            ct => store.CreateAsync(key, title, defaultLocale, context.Actor.Id, ct),
            created => AdminAuditResult.Created(created.Id.ToString("D"), new { key = created.Key, title = created.Title }),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Saves the title and the draft days (<c>adminkit_challenges.manage</c>). The published snapshot does not change.</summary>
    public async Task<ChallengeSummary> SaveDraftAsync(ChallengeSummary program, string title, IReadOnlyList<ChallengeDay> days, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(days);
        await access.EnsurePermissionAsync(ChallengePermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_challenges.save", "challenge_program", program.Id.ToString("D"), Before: new { title = program.Title }, After: new { title, days = days.Count });
        return await audit.WriteAroundAsync(
            entry,
            ct => store.SaveDraftAsync(program.Id, program.Version, title, days, context.Actor.Id, ct),
            saved => AdminAuditResult.Succeeded(new { title = saved.Title, days = days.Count, version = saved.Version }),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Publishes the saved draft as the next snapshot (<c>adminkit_challenges.manage</c>).</summary>
    public async Task<ChallengeSummary> PublishAsync(ChallengeSummary program, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        await access.EnsurePermissionAsync(ChallengePermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_challenges.publish", "challenge_program", program.Id.ToString("D"), Before: new { state = program.State, publishedVersion = program.PublishedVersion });
        return await audit.WriteAroundAsync(
            entry,
            ct => store.PublishAsync(program.Id, program.Version, context.Actor.Id, ct),
            published => AdminAuditResult.Succeeded(new { state = published.State, publishedVersion = published.PublishedVersion }),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops serving the live snapshot (<c>adminkit_challenges.manage</c>).</summary>
    public async Task<ChallengeSummary> UnpublishAsync(ChallengeSummary program, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        await access.EnsurePermissionAsync(ChallengePermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_challenges.unpublish", "challenge_program", program.Id.ToString("D"), Before: new { state = program.State, publishedVersion = program.PublishedVersion });
        return await audit.WriteAroundAsync(
            entry,
            ct => store.UnpublishAsync(program.Id, program.Version, context.Actor.Id, ct),
            unpublished => AdminAuditResult.Succeeded(new { state = unpublished.State }),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a program that was never published (<c>adminkit_challenges.manage</c>).</summary>
    public async Task DeleteAsync(ChallengeSummary program, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        await access.EnsurePermissionAsync(ChallengePermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_challenges.delete", "challenge_program", program.Id.ToString("D"), Before: new { key = program.Key, title = program.Title });
        await audit.WriteAroundAsync(
            entry,
            async ct =>
            {
                await store.DeleteAsync(program.Id, program.Version, ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }
}
