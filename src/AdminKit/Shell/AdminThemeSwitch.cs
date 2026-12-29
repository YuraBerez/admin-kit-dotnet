using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace AdminKit.Shell;

/// <summary>
/// The theme switch: three buttons (automatic, light, dark) in a group. The buttons are plain HTML.
/// <c>adminkit-theme.js</c> handles the click, keeps the choice in the browser and sets
/// <c>aria-pressed</c>, so the switch works in the static sign-in pages and in the interactive
/// shell the same way, without a round trip. It renders nothing when
/// <see cref="AdminKitOptions.ShowThemeSwitch"/> is false.
/// </summary>
internal sealed class AdminThemeSwitch : ComponentBase
{
    // 24x24 icons (sun, moon, monitor), drawn with the text colour.
    private const string Svg = "<svg viewBox=\"0 0 24 24\" width=\"18\" height=\"18\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\">";

    private static readonly (string Mode, string Key, string Icon)[] Modes =
    [
        ("auto", "ThemeAuto", Svg + "<rect x=\"3\" y=\"4\" width=\"18\" height=\"12\" rx=\"2\"/><path d=\"M8 20h8M12 16v4\"/></svg>"),
        ("light", "ThemeLight", Svg + "<circle cx=\"12\" cy=\"12\" r=\"4\"/><path d=\"M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4\"/></svg>"),
        ("dark", "ThemeDark", Svg + "<path d=\"M21 12.8A9 9 0 1 1 11.2 3 7 7 0 0 0 21 12.8z\"/></svg>"),
    ];

    [Inject]
    private IOptions<AdminKitOptions> Options { get; set; } = default!;

    [Inject]
    private IStringLocalizer<AdminKitStrings> L { get; set; } = default!;

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (!Options.Value.ShowThemeSwitch)
        {
            return;
        }

        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "class", "adminkit-theme-switch");
        builder.AddAttribute(2, "role", "group");
        builder.AddAttribute(3, "aria-label", L["ThemeSwitchLabel"].Value);
        foreach (var (mode, key, icon) in Modes)
        {
            builder.OpenElement(4, "button");
            builder.SetKey(mode);
            builder.AddAttribute(5, "type", "button");
            builder.AddAttribute(6, "data-adminkit-theme", mode);
            builder.AddAttribute(7, "aria-pressed", mode == "auto" ? "true" : "false");
            builder.AddAttribute(8, "aria-label", L[key].Value);
            builder.AddAttribute(9, "title", L[key].Value);
            builder.AddMarkupContent(10, icon);
            builder.CloseElement();
        }

        builder.CloseElement();
    }
}
