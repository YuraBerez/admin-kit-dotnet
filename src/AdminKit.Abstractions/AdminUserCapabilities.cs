namespace AdminKit;

/// <summary>What a user store can do in addition to reading. Each flag is one capability interface.</summary>
[Flags]
public enum AdminUserCapabilities
{
    /// <summary>Read only.</summary>
    None = 0,

    /// <summary><see cref="IAdminUserProfileStore"/>: edit the profile fields.</summary>
    EditProfile = 1,

    /// <summary><see cref="IAdminUserEmailStore"/>: start an email change.</summary>
    ChangeEmail = 2,

    /// <summary><see cref="IAdminUserPasswordStore"/>: send a password reset.</summary>
    ResetPassword = 4,

    /// <summary><see cref="IAdminUserBlockStore"/>: block and unblock.</summary>
    Block = 8,
}
