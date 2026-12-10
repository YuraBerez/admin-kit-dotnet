using Microsoft.Extensions.Localization;

// The host's LocalizationOptions.ResourcesPath is global. These attributes keep the lookup at
// Resources/FilesStrings.resx whatever the host sets.
[assembly: ResourceLocation("Resources")]
[assembly: RootNamespace("AdminKit.Files")]

namespace AdminKit.Files;

/// <summary>The marker type of the resources of the Files module.</summary>
internal sealed class FilesStrings
{
    private FilesStrings()
    {
    }
}
