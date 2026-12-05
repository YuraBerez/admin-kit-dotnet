using AdminKit.StoreBilling;

namespace AdminKit;

/// <summary>Adds the billing module, the admin UI over StoreBilling.Entitlements.</summary>
public static class AdminKitBuilderStoreBillingExtensions
{
    /// <summary>
    /// Adds the billing module (ID <c>billing</c>): the permissions <c>billing.read</c>,
    /// <c>billing.grant</c> and <c>billing.catalog</c>, the catalog page, the "Subscriptions"
    /// tab on the user detail page of each mapped user type and, with
    /// <see cref="AdminStoreBillingOptions.UseDeadLetters{TStore}"/>, the dead-letter page. The host registers
    /// StoreBilling and its entitlements store itself
    /// (<c>services.AddStoreBilling().AddEntitlements(...)</c>); the start fails without them.
    /// </summary>
    /// <param name="builder">The AdminKit builder.</param>
    /// <param name="configure">Sets the options. It runs at once.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">An option breaks a rule (from <paramref name="configure"/>).</exception>
    public static AdminKitBuilder AddStoreBilling(this AdminKitBuilder builder, Action<AdminStoreBillingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new AdminStoreBillingOptions();
        configure(options);
        return builder.AddModule(new BillingModule(options.Build()));
    }
}
