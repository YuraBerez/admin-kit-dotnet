using AdminKit.Components;

namespace AdminKit.Users;

/// <summary>The one text of a user time on the user pages: the admin format, and a dash for a missing time.</summary>
internal static class AdminUserTime
{
    /// <summary>The time in the admin time zone, or <paramref name="none"/> (a dash by default) when it is missing.</summary>
    public static string Text(AdminFormat format, DateTimeOffset? value, string? none = null) =>
        value is { } time ? format.DateTime(time) : none ?? AdminUserValues.Empty;
}
