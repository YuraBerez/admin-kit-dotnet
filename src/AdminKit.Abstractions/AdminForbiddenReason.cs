namespace AdminKit;

/// <summary>Why a permission check failed.</summary>
public enum AdminForbiddenReason
{
    /// <summary>No admin is signed in with the AdminKit scheme.</summary>
    NotSignedIn = 0,

    /// <summary>The admin does not have the permission, or the permission is not registered.</summary>
    MissingPermission = 1,

    /// <summary>The permission is sensitive and the session did not pass a multi-factor step.</summary>
    MfaRequired = 2,
}
