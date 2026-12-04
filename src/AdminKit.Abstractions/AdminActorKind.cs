namespace AdminKit;

/// <summary>The kind of an <see cref="AdminActor"/>.</summary>
public enum AdminActorKind
{
    /// <summary>No signed-in admin, for example a sign-in attempt before the admin is known.</summary>
    Anonymous = 0,

    /// <summary>A signed-in admin account.</summary>
    Admin = 1,

    /// <summary>AdminKit itself, for example a command-line command or a background job.</summary>
    System = 2,
}
