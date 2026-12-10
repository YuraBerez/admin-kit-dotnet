using Microsoft.Extensions.Localization;

// The host's LocalizationOptions.ResourcesPath is global. These attributes keep the lookup at
// Resources/FlagsStrings.resx whatever the host sets.
[assembly: ResourceLocation("Resources")]
[assembly: RootNamespace("AdminKit.FeatureFlags")]

namespace AdminKit.FeatureFlags;

/// <summary>The marker type of the resources of the feature flags module.</summary>
internal sealed class FlagsStrings
{
    private FlagsStrings()
    {
    }
}
