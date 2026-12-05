namespace AdminKit.Authorization;

/// <summary>The result of a page check with route values: allowed, forbidden with a reason, or not found (an unknown user type).</summary>
internal readonly record struct AdminPageDecision(bool IsNotFound, AdminForbiddenReason? Reason)
{
    public static AdminPageDecision Allowed => default;

    public static AdminPageDecision NotFound => new(true, null);

    public bool IsAllowed => !IsNotFound && Reason is null;

    public static AdminPageDecision From(AdminForbiddenReason? reason) => new(false, reason);
}
