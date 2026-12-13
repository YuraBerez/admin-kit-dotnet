namespace AdminKit.Users;

/// <summary>The built-in user widgets of a user type whose store implements <see cref="IAdminUserStatsStore"/>.</summary>
internal static class AdminUserStatsKinds
{
    public const string New = "new";
    public const string Active = "active";
    public const string Blocked = "blocked";
    public const string Unconfirmed = "unconfirmed";
    public const string Latest = "latest";

    /// <summary>Kind, title key (it has the user type name as {0}), order, width and the store parts that the widget needs.</summary>
    public static readonly (string Kind, string Title, int Order, AdminWidgetWidth Width, AdminUserStatsParts Needs)[] All =
    [
        (New, "WidgetUsersNew", 100, AdminWidgetWidth.TwoThirds, AdminUserStatsParts.Created),
        (Active, "WidgetUsersActive", 110, AdminWidgetWidth.Third, AdminUserStatsParts.LastSignIn),
        (Blocked, "WidgetUsersBlocked", 120, AdminWidgetWidth.Third, AdminUserStatsParts.Blocked),
        (Unconfirmed, "WidgetUsersUnconfirmed", 130, AdminWidgetWidth.Third, AdminUserStatsParts.EmailConfirmation),
        (Latest, "WidgetUsersLatest", 140, AdminWidgetWidth.TwoThirds, AdminUserStatsParts.Created),
    ];
}
