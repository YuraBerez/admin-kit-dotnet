using System.Text;
using Microsoft.AspNetCore.Components.Rendering;
using MudBlazor;

namespace AdminKit.Shell;

/// <summary>
/// The dark palette of the theme as CSS variables under <c>prefers-color-scheme: dark</c>. The
/// shell renders the light theme with a normal <see cref="MudThemeProvider"/> and this component
/// after it (with <c>IsDarkMode</c> true), so the browser picks the palette of the system setting:
/// with no script, without a light flash before the circuit starts, and also on the static pages.
/// </summary>
internal sealed class AdminDarkThemeStyle : MudThemeProvider
{
    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        var css = new StringBuilder("<style class=\"adminkit-dark-theme\">@media (prefers-color-scheme: dark){");
        css.Append(GetTheme().PseudoCss.Scope).Append('{');
        GenerateTheme(css);
        css.Append("}}</style>");
        builder.AddMarkupContent(0, css.ToString());
    }
}
