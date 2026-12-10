namespace AdminKit.Sample;

/// <summary>
/// The feature flags side of the sample: the declared keys, and one options class that follows a
/// change with no restart (<c>AddLiveOptions</c>). The sample reads the keys only through
/// <c>IConfiguration</c> and <c>IOptions&lt;CheckoutOptions&gt;</c>, as a host does.
/// </summary>
internal static class SampleFlags
{
    public static AdminFeatureFlagsBuilder Declare(AdminFeatureFlagsBuilder flags) => flags
        .AddFlag("Checkout:NewFlow", d =>
        {
            d.Description = "New checkout pages for every customer.";
            d.Group = "Checkout";
        })
        .AddFlag("Checkout:Express", d =>
        {
            d.Description = "One-click checkout. Needs the new flow.";
            d.Group = "Checkout";
        })
        .Requires("Checkout:Express", "Checkout:NewFlow")
        .AddInteger("Checkout:MaxItems", d =>
        {
            d.Description = "The most items in one order.";
            d.Group = "Checkout";
            d.Min = 1;
            d.Max = 100;
            d.Default = 20;
        })
        .AddString("Banner:Text", d =>
        {
            d.Description = "The banner text of the home page.";
            d.Group = "Content";
            d.MaxLength = 200;
            d.Default = "Welcome";
            d.Public = true;
        })
        .AddJson("Home:Sections", d =>
        {
            d.Description = "The sections of the home page, as a JSON array.";
            d.Group = "Content";
            d.MaxBytes = 4096;
            d.Public = true;
        })
        // The admin can make more keys under "RemoteConfig:" on the page, with no deploy.
        .AllowDynamicKeys()
        // IOptions<CheckoutOptions> shows the current value of the "Checkout" section.
        .AddLiveOptions<CheckoutOptions>("Checkout");
}

/// <summary>The options of the "Checkout" section. A consumer reads <c>Value</c> at each use.</summary>
internal sealed class CheckoutOptions
{
    /// <summary>Gets or sets the most items in one order.</summary>
    public int MaxItems { get; set; } = 20;

    /// <summary>Gets or sets a value that tells whether the new checkout pages are on.</summary>
    public bool NewFlow { get; set; }
}
