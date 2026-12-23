namespace AdminKit.Quiz;

/// <summary>
/// The only path from the admin pages to the quiz store. Every method checks its permission first,
/// takes the actor from the admin context and writes an audit entry around the change. A refused
/// change is a <see cref="QuizException"/> that the page shows; it never reaches the error boundary.
/// </summary>
internal sealed class QuizService(IAdminAuthorization access, IAdminContext context, IAdminAuditLog audit, IQuizStore store)
{
    /// <summary>Whether the admin may edit, publish and unpublish (<c>adminkit_quiz.manage</c>).</summary>
    public Task<bool> CanManageAsync(CancellationToken cancellationToken) =>
        access.HasPermissionAsync(QuizPermissions.Manage, cancellationToken);

    /// <summary>Lists the quizzes (<c>adminkit_quiz.view</c>).</summary>
    public async Task<IReadOnlyList<QuizSummary>> ListAsync(CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(QuizPermissions.View, cancellationToken).ConfigureAwait(false);
        return await store.ListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a quiz with its draft steps (<c>adminkit_quiz.view</c>).</summary>
    public async Task<QuizDraft?> GetDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(QuizPermissions.View, cancellationToken).ConfigureAwait(false);
        return await store.GetDraftAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates an empty draft quiz (<c>adminkit_quiz.manage</c>).</summary>
    public async Task<QuizSummary> CreateAsync(string key, string title, CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(QuizPermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_quiz.create", "quiz", null, After: new { key, title });
        return await audit.WriteAroundAsync(
            entry,
            ct => store.CreateAsync(key, title, context.Actor.Id, ct),
            created => AdminAuditResult.Created(created.Id.ToString("D"), new { key = created.Key, title = created.Title }),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Saves the title and the draft steps (<c>adminkit_quiz.manage</c>). The published snapshot does not change.</summary>
    public async Task<QuizSummary> SaveDraftAsync(QuizSummary quiz, string title, IReadOnlyList<QuizStep> steps, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quiz);
        ArgumentNullException.ThrowIfNull(steps);
        await access.EnsurePermissionAsync(QuizPermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_quiz.save", "quiz", quiz.Id.ToString("D"), Before: new { title = quiz.Title }, After: new { title, steps = steps.Count });
        return await audit.WriteAroundAsync(
            entry,
            ct => store.SaveDraftAsync(quiz.Id, quiz.Version, title, steps, context.Actor.Id, ct),
            saved => AdminAuditResult.Succeeded(new { title = saved.Title, steps = steps.Count, version = saved.Version }),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Publishes the saved draft as the next snapshot (<c>adminkit_quiz.manage</c>).</summary>
    public async Task<QuizSummary> PublishAsync(QuizSummary quiz, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quiz);
        await access.EnsurePermissionAsync(QuizPermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_quiz.publish", "quiz", quiz.Id.ToString("D"), Before: new { state = quiz.State, publishedVersion = quiz.PublishedVersion });
        return await audit.WriteAroundAsync(
            entry,
            ct => store.PublishAsync(quiz.Id, quiz.Version, context.Actor.Id, ct),
            published => AdminAuditResult.Succeeded(new { state = published.State, publishedVersion = published.PublishedVersion }),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops serving the live snapshot (<c>adminkit_quiz.manage</c>).</summary>
    public async Task<QuizSummary> UnpublishAsync(QuizSummary quiz, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quiz);
        await access.EnsurePermissionAsync(QuizPermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_quiz.unpublish", "quiz", quiz.Id.ToString("D"), Before: new { state = quiz.State, publishedVersion = quiz.PublishedVersion });
        return await audit.WriteAroundAsync(
            entry,
            ct => store.UnpublishAsync(quiz.Id, quiz.Version, context.Actor.Id, ct),
            unpublished => AdminAuditResult.Succeeded(new { state = unpublished.State }),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a quiz that was never published (<c>adminkit_quiz.manage</c>).</summary>
    public async Task DeleteAsync(QuizSummary quiz, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quiz);
        await access.EnsurePermissionAsync(QuizPermissions.Manage, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("adminkit_quiz.delete", "quiz", quiz.Id.ToString("D"), Before: new { key = quiz.Key, title = quiz.Title });
        await audit.WriteAroundAsync(
            entry,
            async ct =>
            {
                await store.DeleteAsync(quiz.Id, quiz.Version, ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }
}
