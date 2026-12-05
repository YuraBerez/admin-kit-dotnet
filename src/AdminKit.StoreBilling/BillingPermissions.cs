namespace AdminKit.StoreBilling;

/// <summary>The permissions of the billing module. The names are the public contract of the module.</summary>
internal static class BillingPermissions
{
    /// <summary>Catalog page, subscriptions tab, dead-letter page. Admin and Manager.</summary>
    public const string Read = "billing.read";

    /// <summary>Grant and revoke manual access. Admin; sensitive.</summary>
    public const string Grant = "billing.grant";

    /// <summary>Change the catalog. No default role (SuperAdmin only); sensitive.</summary>
    public const string Catalog = "billing.catalog";
}
