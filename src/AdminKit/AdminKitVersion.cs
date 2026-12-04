using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdminKit;

/// <summary>
/// Shows the AdminKit package version. A placeholder component until the admin shell exists.
/// </summary>
public sealed class AdminKitVersion : ComponentBase
{
    /// <summary>The informational version of the AdminKit assembly.</summary>
    public static string Version { get; } =
        typeof(AdminKitVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "span");
        builder.AddAttribute(1, "class", "adminkit-version");
        builder.AddContent(2, $"AdminKit {Version}");
        builder.CloseElement();
    }
}
