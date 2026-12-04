using Microsoft.Extensions.Localization;

// The host's LocalizationOptions.ResourcesPath is global. These attributes keep the AdminKit lookup
// at Resources/AdminKitStrings.resx whatever the host sets.
[assembly: ResourceLocation("Resources")]
[assembly: RootNamespace("AdminKit")]

namespace AdminKit;

/// <summary>
/// The marker type of the shell strings in <c>Resources/AdminKitStrings.resx</c> (neutral = English).
/// Components inject <c>IStringLocalizer&lt;AdminKitStrings&gt;</c>. The class is not next to the
/// <c>.resx</c> file on purpose: then the resource name stays <c>AdminKit.Resources.AdminKitStrings</c>.
/// </summary>
internal sealed class AdminKitStrings
{
    private AdminKitStrings()
    {
    }
}
