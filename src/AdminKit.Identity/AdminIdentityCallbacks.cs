namespace AdminKit;

/// <summary>The context of <see cref="AdminIdentityUserOptions{TUser}.SendEmailChangeConfirmation"/>.</summary>
/// <typeparam name="TUser">The Identity user class.</typeparam>
public sealed class AdminIdentityEmailChangeContext<TUser>
    where TUser : class
{
    /// <summary>The services of the scope of the store call.</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>The user.</summary>
    public required TUser User { get; init; }

    /// <summary>The new email.</summary>
    public required string NewEmail { get; init; }

    /// <summary>The change email token. Use it only in the confirmation link. Never log or store it.</summary>
    public required string Token { get; init; }
}

/// <summary>The context of <see cref="AdminIdentityUserOptions{TUser}.NotifyOldEmail"/>. It has no token.</summary>
/// <typeparam name="TUser">The Identity user class.</typeparam>
public sealed class AdminIdentityEmailChangeNoticeContext<TUser>
    where TUser : class
{
    /// <summary>The services of the scope of the store call.</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>The user.</summary>
    public required TUser User { get; init; }

    /// <summary>The current (old) email.</summary>
    public required string OldEmail { get; init; }

    /// <summary>The requested new email.</summary>
    public required string NewEmail { get; init; }
}

/// <summary>
/// The context of <see cref="AdminIdentityUserOptions{TUser}.SendPasswordReset"/>. Send the
/// message only to <see cref="ConfirmedEmail"/> or <see cref="ConfirmedPhoneNumber"/>.
/// </summary>
/// <typeparam name="TUser">The Identity user class.</typeparam>
public sealed class AdminIdentityPasswordResetContext<TUser>
    where TUser : class
{
    /// <summary>The services of the scope of the store call.</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>The user.</summary>
    public required TUser User { get; init; }

    /// <summary>The password reset token. Use it only in the reset link. Never log or store it.</summary>
    public required string Token { get; init; }

    /// <summary>The email of the user when it is confirmed, else null.</summary>
    public string? ConfirmedEmail { get; init; }

    /// <summary>The phone number of the user when it is confirmed, else null.</summary>
    public string? ConfirmedPhoneNumber { get; init; }
}

/// <summary>The context of <see cref="AdminIdentityUserOptions{TUser}.OnBlockChanged"/>.</summary>
/// <typeparam name="TUser">The Identity user class.</typeparam>
public sealed class AdminIdentityBlockContext<TUser>
    where TUser : class
{
    /// <summary>The services of the scope of the store call.</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>The user, after the save.</summary>
    public required TUser User { get; init; }

    /// <summary>True after a block, false after an unblock.</summary>
    public required bool Blocked { get; init; }
}
