namespace AdminKit.StoreBilling.Tabs;

/// <summary>
/// The tab component types of the mapped user types. AdminKit registers a component type once in
/// a slot, so the first mapped user type gets <see cref="SubscriptionsTab"/> and each next one a
/// derived type here (at most <see cref="AdminStoreBillingOptions.MaxUserTypes"/>). The user type
/// of each tab is a registered user type, or the AdminKit start fails (rule V17).
/// </summary>
internal static class SubscriptionsTabSlots
{
    /// <summary>The title key of the tab in the module strings.</summary>
    public const string Title = "BillingSubscriptionsTab";

    /// <summary>Adds the tab of the mapped user type at <paramref name="index"/>, with <c>billing.read</c>.</summary>
    public static IAdminModuleBuilder AddTab(IAdminModuleBuilder builder, int index, string userType) => index switch
    {
        0 => builder.AddUserTab<SubscriptionsTab>(Title, BillingPermissions.Read, userType),
        1 => builder.AddUserTab<Slot1>(Title, BillingPermissions.Read, userType),
        2 => builder.AddUserTab<Slot2>(Title, BillingPermissions.Read, userType),
        3 => builder.AddUserTab<Slot3>(Title, BillingPermissions.Read, userType),
        4 => builder.AddUserTab<Slot4>(Title, BillingPermissions.Read, userType),
        5 => builder.AddUserTab<Slot5>(Title, BillingPermissions.Read, userType),
        6 => builder.AddUserTab<Slot6>(Title, BillingPermissions.Read, userType),
        7 => builder.AddUserTab<Slot7>(Title, BillingPermissions.Read, userType),
        _ => throw new ArgumentOutOfRangeException(nameof(index), index, "At most 8 user types are mapped."),
    };

    private sealed class Slot1 : SubscriptionsTab;

    private sealed class Slot2 : SubscriptionsTab;

    private sealed class Slot3 : SubscriptionsTab;

    private sealed class Slot4 : SubscriptionsTab;

    private sealed class Slot5 : SubscriptionsTab;

    private sealed class Slot6 : SubscriptionsTab;

    private sealed class Slot7 : SubscriptionsTab;
}
