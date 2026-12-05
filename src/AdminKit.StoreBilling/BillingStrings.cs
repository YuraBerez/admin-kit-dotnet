using Microsoft.Extensions.Localization;

// The host's LocalizationOptions.ResourcesPath is global. These attributes keep the lookup at
// Resources/BillingStrings.resx whatever the host sets.
[assembly: ResourceLocation("Resources")]
[assembly: RootNamespace("AdminKit.StoreBilling")]

namespace AdminKit.StoreBilling;

/// <summary>
/// The marker type of the module strings in <c>Resources/BillingStrings.resx</c> (neutral =
/// English). The class is not next to the <c>.resx</c> file on purpose: then the resource name
/// stays <c>AdminKit.StoreBilling.Resources.BillingStrings</c>.
/// </summary>
internal sealed class BillingStrings
{
    private BillingStrings()
    {
    }
}
