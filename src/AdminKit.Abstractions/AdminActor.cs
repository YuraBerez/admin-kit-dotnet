namespace AdminKit;

/// <summary>Who does an action, for authorization and audit.</summary>
/// <param name="Id">The admin ID, <c>system:&lt;job&gt;</c> for a system actor, or <c>anonymous</c>.</param>
/// <param name="DisplayName">The name to show and to copy into the audit entry.</param>
/// <param name="Kind">The kind of actor.</param>
public sealed record AdminActor(string Id, string DisplayName, AdminActorKind Kind)
{
    /// <summary>The actor when no admin is signed in.</summary>
    public static AdminActor Anonymous { get; } = new("anonymous", "anonymous", AdminActorKind.Anonymous);

    /// <summary>Creates the system actor of a job, with the ID <c>system:&lt;job&gt;</c>.</summary>
    /// <param name="job">The job name, for example <c>cli</c>.</param>
    /// <returns>The system actor.</returns>
    /// <exception cref="ArgumentException"><paramref name="job"/> is null, empty or white space.</exception>
    public static AdminActor System(string job)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        var id = "system:" + job;
        return new AdminActor(id, id, AdminActorKind.System);
    }
}
