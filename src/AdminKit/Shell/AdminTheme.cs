using System.Globalization;
using MudBlazor;

namespace AdminKit.Shell;

/// <summary>
/// The colours of the admin, light and dark, from one brand colour
/// (<see cref="AdminKitOptions.PrimaryColor"/>): the MudBlazor theme of the shell and the primary
/// tokens of the static sign-in pages. The neutral colours are the same as the <c>--adminkit-*</c>
/// tokens in <c>adminkit.css</c>. A brand colour with too little contrast is made darker (light
/// mode) or lighter (dark mode) until text and controls in that colour stay readable.
/// </summary>
internal sealed class AdminTheme
{
    /// <summary>The brand colour when the host sets none.</summary>
    public const string DefaultPrimary = "#4F46E5";

    // The surfaces the primary colour is drawn on: white (light) and the dark surface.
    private const string LightSurface = "#FFFFFF";
    private const string DarkSurface = "#18181B";

    // The neutral and status colours of both modes. The MudBlazor palette and the --adminkit-* colour
    // tokens both read these, so a colour is defined once (a contrast test checks the pairs).
    private static readonly Palette Light = new()
    {
        Background = "#FAFAFA",
        BackgroundGray = "#F4F4F5",
        Surface = LightSurface,
        Text = "#18181B",
        TextSecondary = "#52525B",
        TextDisabled = "#A1A1AA",
        Icon = "#71717A",
        ActionDefault = "#52525B",
        Disabled = "#71717A",
        DisabledBackground = "#F4F4F5",
        Border = "#8A8A93",
        BorderHover = "#3F3F46",
        Line = "#E4E4E7",
        Readonly = "#F4F4F5",
        HoverOpacity = 0.06,
        Danger = "#DC2626",
        Success = "#16A34A",
        Warning = "#B45309",
        Info = "#2563EB",
        Error = "#B91C1C",
        ErrorBackground = "#FEF2F2",
        Notice = "#1D4ED8",
        NoticeBackground = "#EFF6FF",
        InverseBackground = "#18181B",
        InverseText = "#FAFAFA",
        ShadowSmall = "0 1px 2px rgba(0, 0, 0, 0.06)",
        ShadowMedium = "0 1px 2px rgba(0, 0, 0, 0.04), 0 8px 24px rgba(0, 0, 0, 0.06)",
        ShadowLarge = "0 5px 5px -3px rgba(0, 0, 0, 0.2), 0 8px 10px 1px rgba(0, 0, 0, 0.14), 0 3px 14px 2px rgba(0, 0, 0, 0.12)",
    };

    private static readonly Palette Dark = new()
    {
        Background = "#0F0F11",
        BackgroundGray = "#18181B",
        Surface = DarkSurface,
        Text = "#F4F4F5",
        TextSecondary = "#A1A1AA",
        TextDisabled = "#52525B",
        Icon = "#A1A1AA",
        ActionDefault = "#A1A1AA",
        Disabled = "#8A8A93",
        DisabledBackground = "#27272A",
        Border = "#71717A",
        BorderHover = "#D4D4D8",
        Line = "#27272A",
        Readonly = "#27272A",
        HoverOpacity = 0.08,
        Danger = "#F87171",
        Success = "#4ADE80",
        Warning = "#FBBF24",
        Info = "#60A5FA",
        Error = "#FCA5A5",
        ErrorBackground = "#3B1515",
        Notice = "#93C5FD",
        NoticeBackground = "#172554",
        InverseBackground = "#18181B",
        InverseText = "#FAFAFA",
        ShadowSmall = "0 1px 2px rgba(0, 0, 0, 0.4)",
        ShadowMedium = "0 1px 2px rgba(0, 0, 0, 0.4), 0 8px 24px rgba(0, 0, 0, 0.4)",
        ShadowLarge = "0 5px 5px -3px rgba(0, 0, 0, 0.5), 0 8px 10px 1px rgba(0, 0, 0, 0.4), 0 3px 14px 2px rgba(0, 0, 0, 0.4)",
    };

    // Radius, font size, content width and focus ring: the same in both modes.
    private static readonly List<KeyValuePair<string, string>> CommonTokens =
    [
        new("--adminkit-radius-sm", "4px"),
        new("--adminkit-radius-md", "8px"),
        new("--adminkit-radius-lg", "12px"),
        new("--adminkit-radius-pill", "999px"),
        new("--adminkit-font-xs", "0.75rem"),
        new("--adminkit-font-sm", "0.8125rem"),
        new("--adminkit-font-md", "0.875rem"),
        new("--adminkit-font-lg", "1rem"),
        new("--adminkit-font-xl", "1.25rem"),
        new("--adminkit-font-2xl", "1.75rem"),
        new("--adminkit-content-width", "80rem"),
        new("--adminkit-focus-ring", "2px solid var(--adminkit-primary)"),
        new("--adminkit-focus-offset", "2px"),
    ];

    private static readonly string[] Fonts = ["-apple-system", "BlinkMacSystemFont", "Segoe UI", "Roboto", "Helvetica", "Arial", "sans-serif"];

    public AdminTheme(string? primaryColor)
    {
        var brand = Parse(primaryColor ?? DefaultPrimary);
        LightPrimary = Readable(brand, Parse(LightSurface), 4.5, toward: Black);
        DarkPrimary = Readable(brand, Parse(DarkSurface), 4.5, toward: White);
        LightHover = Hex(Mix(Parse(LightPrimary), Black, 0.12));
        DarkHover = Hex(Mix(Parse(DarkPrimary), White, 0.15));
        LightOnPrimary = OnColor(LightPrimary);
        DarkOnPrimary = OnColor(DarkPrimary);
        Theme = BuildTheme();
        LightTokens = Colors(Light, LightPrimary, LightHover, LightOnPrimary);
        DarkTokens = Colors(Dark, DarkPrimary, DarkHover, DarkOnPrimary);
    }

    /// <summary>The primary colour in light mode, <c>#RRGGBB</c>.</summary>
    public string LightPrimary { get; }

    /// <summary>The primary colour in dark mode, <c>#RRGGBB</c>.</summary>
    public string DarkPrimary { get; }

    /// <summary>The hover colour of a primary button in light mode.</summary>
    public string LightHover { get; }

    /// <summary>The hover colour of a primary button in dark mode.</summary>
    public string DarkHover { get; }

    /// <summary>The text colour on the light primary colour (white or near black).</summary>
    public string LightOnPrimary { get; }

    /// <summary>The text colour on the dark primary colour (white or near black).</summary>
    public string DarkOnPrimary { get; }

    /// <summary>The MudBlazor theme of the shell, with the light and the dark palette.</summary>
    public MudTheme Theme { get; }

    /// <summary>
    /// A <c>&lt;style&gt;</c> element with the one token layer of the shell and the sign-in pages
    /// (<c>--adminkit-*</c> custom properties on <c>:root</c>). The light values are the default. The
    /// dark values are under <c>prefers-color-scheme: dark</c> (the auto case, unless the page has
    /// <c>data-theme="light"</c>) and under <c>data-theme="dark"</c> (the choice of the theme switch).
    /// Only validated hex colours and fixed values go in.
    /// </summary>
    public string TokenStyle =>
        "<style>:root{color-scheme:light;" + Declarations(Common) + Declarations(LightTokens) + "}"
        + "@media (prefers-color-scheme: dark){:root:not([data-theme=\"light\"]){color-scheme:dark;" + Declarations(DarkTokens) + "}}"
        + ":root[data-theme=\"dark\"]{color-scheme:dark;" + Declarations(DarkTokens) + "}</style>";

    /// <summary>The tokens that are the same in light and dark mode: radius, font size, content width, focus ring.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Common { get; } = CommonTokens;

    /// <summary>The <c>--adminkit-*</c> tokens of light mode: colours and shadows.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> LightTokens { get; private set; } = [];

    /// <summary>The <c>--adminkit-*</c> tokens of dark mode: the same names as <see cref="LightTokens"/>.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> DarkTokens { get; private set; } = [];

    private static (double R, double G, double B) White => (255, 255, 255);

    private static (double R, double G, double B) Black => (0, 0, 0);

    /// <summary>True for a colour in the form <c>#RRGGBB</c>.</summary>
    public static bool IsHexColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);

    /// <summary>The WCAG contrast ratio of two <c>#RRGGBB</c> colours.</summary>
    public static double Contrast(string first, string second) => Contrast(Parse(first), Parse(second));

    private static string Declarations(IEnumerable<KeyValuePair<string, string>> tokens) =>
        string.Concat(tokens.Select(t => $"{t.Key}:{t.Value};"));

    private static List<KeyValuePair<string, string>> Colors(Palette p, string primary, string hover, string onPrimary) =>
    [
        new("--adminkit-primary", primary),
        new("--adminkit-primary-hover", hover),
        new("--adminkit-on-primary", onPrimary),
        new("--adminkit-background", p.Background),
        new("--adminkit-background-gray", p.BackgroundGray),
        new("--adminkit-surface", p.Surface),
        new("--adminkit-text", p.Text),
        new("--adminkit-text-secondary", p.TextSecondary),
        new("--adminkit-text-disabled", p.TextDisabled),
        new("--adminkit-icon", p.Icon),
        new("--adminkit-border", p.Border),
        new("--adminkit-border-hover", p.BorderHover),
        new("--adminkit-line", p.Line),
        new("--adminkit-card-border", p.Line),
        new("--adminkit-readonly", p.Readonly),
        new("--adminkit-disabled", p.Disabled),
        new("--adminkit-disabled-background", p.DisabledBackground),
        new("--adminkit-hover", $"color-mix(in srgb, {p.ActionDefault} {p.HoverOpacity * 100:0}%, transparent)"),
        new("--adminkit-danger", p.Danger),
        new("--adminkit-success", p.Success),
        new("--adminkit-warning", p.Warning),
        new("--adminkit-info", p.Info),
        new("--adminkit-error", p.Error),
        new("--adminkit-error-background", p.ErrorBackground),
        new("--adminkit-notice", p.Notice),
        new("--adminkit-notice-background", p.NoticeBackground),
        new("--adminkit-inverse-background", p.InverseBackground),
        new("--adminkit-inverse-text", p.InverseText),
        new("--adminkit-qr-background", "#FFFFFF"),
        new("--adminkit-shadow-sm", p.ShadowSmall),
        new("--adminkit-shadow-md", p.ShadowMedium),
        new("--adminkit-shadow", "var(--adminkit-shadow-md)"),
        new("--adminkit-shadow-lg", p.ShadowLarge),
    ];

    private MudTheme BuildTheme() => new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = LightPrimary,
            PrimaryContrastText = LightOnPrimary,
            PrimaryDarken = LightHover,
            PrimaryLighten = Hex(Mix(Parse(LightPrimary), White, 0.85)),
            Secondary = "#52525B",
            SecondaryContrastText = "#FFFFFF",
            Tertiary = "#0D9488",
            Info = Light.Info,
            Success = Light.Success,
            // White text on the light success green is 3.3:1 (a success toast fails axe color-contrast); dark text is 6.4:1.
            SuccessContrastText = "#09090B",
            Warning = Light.Warning,
            Error = Light.Danger,
            Dark = "#27272A",
            Black = "#18181B",
            Background = Light.Background,
            BackgroundGray = Light.BackgroundGray,
            Surface = LightSurface,
            AppbarBackground = LightSurface,
            AppbarText = "#18181B",
            DrawerBackground = Light.Background,
            DrawerText = "#3F3F46",
            DrawerIcon = Light.Icon,
            TextPrimary = Light.Text,
            TextSecondary = Light.TextSecondary,
            TextDisabled = Light.TextDisabled,
            ActionDefault = Light.ActionDefault,
            ActionDisabled = Light.Disabled,
            ActionDisabledBackground = Light.DisabledBackground,
            LinesDefault = Light.Line,
            LinesInputs = Light.Border,
            TableLines = Light.Line,
            TableStriped = "#FAFAFA",
            TableHover = "#F4F4F5",
            Divider = Light.Line,
            DividerLight = "#F4F4F5",
            Skeleton = "#F4F4F5",
            HoverOpacity = Light.HoverOpacity,
        },
        PaletteDark = new PaletteDark
        {
            Primary = DarkPrimary,
            PrimaryContrastText = DarkOnPrimary,
            PrimaryDarken = DarkHover,
            PrimaryLighten = Hex(Mix(Parse(DarkPrimary), Parse(DarkSurface), 0.8)),
            Secondary = "#A1A1AA",
            SecondaryContrastText = "#18181B",
            Tertiary = "#2DD4BF",
            Info = Dark.Info,
            InfoContrastText = "#09090B",
            Success = Dark.Success,
            SuccessContrastText = "#09090B",
            Warning = Dark.Warning,
            WarningContrastText = "#09090B",
            Error = Dark.Danger,
            ErrorContrastText = "#09090B",
            Dark = "#27272A",
            Black = "#09090B",
            White = "#FFFFFF",
            Background = Dark.Background,
            BackgroundGray = Dark.BackgroundGray,
            Surface = DarkSurface,
            AppbarBackground = DarkSurface,
            AppbarText = "#F4F4F5",
            DrawerBackground = Dark.Background,
            DrawerText = "#D4D4D8",
            DrawerIcon = Dark.Icon,
            TextPrimary = Dark.Text,
            TextSecondary = Dark.TextSecondary,
            TextDisabled = Dark.TextDisabled,
            ActionDefault = Dark.ActionDefault,
            ActionDisabled = Dark.Disabled,
            ActionDisabledBackground = Dark.DisabledBackground,
            LinesDefault = Dark.Line,
            LinesInputs = Dark.Border,
            TableLines = Dark.Line,
            TableStriped = "#141416",
            TableHover = "#202024",
            Divider = Dark.Line,
            DividerLight = "#1F1F23",
            Skeleton = "#27272A",
            OverlayDark = "rgba(0,0,0,0.6)",
            HoverOpacity = Dark.HoverOpacity,
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "8px",
            AppbarHeight = "56px",
            DrawerWidthLeft = "240px",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = Fonts, FontSize = ".875rem", LineHeight = "1.5", LetterSpacing = "normal" },
            H4 = new H4Typography { FontFamily = Fonts, FontSize = "1.5rem", FontWeight = "600", LineHeight = "1.3", LetterSpacing = "-0.01em" },
            H5 = new H5Typography { FontFamily = Fonts, FontSize = "1.25rem", FontWeight = "600", LineHeight = "1.4", LetterSpacing = "-0.005em" },
            H6 = new H6Typography { FontFamily = Fonts, FontSize = "1rem", FontWeight = "600", LineHeight = "1.5", LetterSpacing = "normal" },
            Subtitle1 = new Subtitle1Typography { FontFamily = Fonts, FontSize = ".875rem", FontWeight = "600", LineHeight = "1.5", LetterSpacing = "normal" },
            Subtitle2 = new Subtitle2Typography { FontFamily = Fonts, FontSize = ".8125rem", FontWeight = "600", LineHeight = "1.5", LetterSpacing = "normal" },
            Body1 = new Body1Typography { FontFamily = Fonts, FontSize = ".875rem", LineHeight = "1.5", LetterSpacing = "normal" },
            Body2 = new Body2Typography { FontFamily = Fonts, FontSize = ".8125rem", LineHeight = "1.5", LetterSpacing = "normal" },
            Button = new ButtonTypography { FontFamily = Fonts, FontSize = ".875rem", FontWeight = "500", LineHeight = "1.75", LetterSpacing = "normal", TextTransform = "none" },
            Caption = new CaptionTypography { FontFamily = Fonts, FontSize = ".75rem", LineHeight = "1.5", LetterSpacing = "normal" },
        },
    };

    // Mixes the colour toward a dark (light mode) or light (dark mode) end until it has the contrast.
    private static string Readable((double R, double G, double B) color, (double R, double G, double B) surface, double ratio, (double R, double G, double B) toward)
    {
        for (var amount = 0.0; amount < 1.0; amount += 0.05)
        {
            var candidate = Mix(color, toward, amount);
            if (Contrast(candidate, surface) >= ratio)
            {
                return Hex(candidate);
            }
        }

        return Hex(toward);
    }

    private static (double R, double G, double B) Mix((double R, double G, double B) color, (double R, double G, double B) other, double amount) =>
        (color.R + ((other.R - color.R) * amount), color.G + ((other.G - color.G) * amount), color.B + ((other.B - color.B) * amount));

    // White text, or near-black text when it has the better contrast.
    private static string OnColor(string color)
    {
        var parsed = Parse(color);
        return Contrast(parsed, White) >= Contrast(parsed, Parse("#09090B")) ? "#FFFFFF" : "#09090B";
    }

    private static double Contrast((double R, double G, double B) first, (double R, double G, double B) second)
    {
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance((double R, double G, double B) color) =>
        (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));

    private static double Channel(double value)
    {
        var c = Math.Round(value) / 255.0;
        return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static (double R, double G, double B) Parse(string hex) =>
        (Component(hex, 1), Component(hex, 3), Component(hex, 5));

    private static double Component(string hex, int start) =>
        int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static string Hex((double R, double G, double B) color) =>
        string.Create(CultureInfo.InvariantCulture, $"#{(int)Math.Round(color.R):X2}{(int)Math.Round(color.G):X2}{(int)Math.Round(color.B):X2}");

    private sealed record Palette
    {
        public required string Background { get; init; }
        public required string BackgroundGray { get; init; }
        public required string Surface { get; init; }
        public required string Text { get; init; }
        public required string TextSecondary { get; init; }
        public required string TextDisabled { get; init; }
        public required string Icon { get; init; }
        public required string ActionDefault { get; init; }
        public required string Disabled { get; init; }
        public required string DisabledBackground { get; init; }
        public required string Border { get; init; }
        public required string BorderHover { get; init; }
        public required string Line { get; init; }
        public required string Readonly { get; init; }
        public required double HoverOpacity { get; init; }
        public required string Danger { get; init; }
        public required string Success { get; init; }
        public required string Warning { get; init; }
        public required string Info { get; init; }
        public required string Error { get; init; }
        public required string ErrorBackground { get; init; }
        public required string Notice { get; init; }
        public required string NoticeBackground { get; init; }
        public required string InverseBackground { get; init; }
        public required string InverseText { get; init; }
        public required string ShadowSmall { get; init; }
        public required string ShadowMedium { get; init; }
        public required string ShadowLarge { get; init; }
    }
}
