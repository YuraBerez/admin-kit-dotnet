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
    /// A <c>&lt;style&gt;</c> element that sets the primary tokens of the sign-in pages, with the
    /// dark values under <c>prefers-color-scheme: dark</c>. Only validated hex colours go in.
    /// </summary>
    public string SignInStyle =>
        "<style>.adminkit-signin{" + Tokens(LightPrimary, LightHover, LightOnPrimary) + "}"
        + "@media (prefers-color-scheme: dark){.adminkit-signin{" + Tokens(DarkPrimary, DarkHover, DarkOnPrimary) + "}}</style>";

    private static (double R, double G, double B) White => (255, 255, 255);

    private static (double R, double G, double B) Black => (0, 0, 0);

    /// <summary>True for a colour in the form <c>#RRGGBB</c>.</summary>
    public static bool IsHexColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);

    /// <summary>The WCAG contrast ratio of two <c>#RRGGBB</c> colours.</summary>
    public static double Contrast(string first, string second) => Contrast(Parse(first), Parse(second));

    private static string Tokens(string primary, string hover, string onPrimary) =>
        $"--adminkit-primary:{primary};--adminkit-primary-hover:{hover};--adminkit-on-primary:{onPrimary};";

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
            Info = "#2563EB",
            Success = "#16A34A",
            Warning = "#B45309",
            Error = "#DC2626",
            Dark = "#27272A",
            Black = "#18181B",
            Background = "#FAFAFA",
            BackgroundGray = "#F4F4F5",
            Surface = LightSurface,
            AppbarBackground = LightSurface,
            AppbarText = "#18181B",
            DrawerBackground = "#FAFAFA",
            DrawerText = "#3F3F46",
            DrawerIcon = "#71717A",
            TextPrimary = "#18181B",
            TextSecondary = "#52525B",
            TextDisabled = "#A1A1AA",
            ActionDefault = "#52525B",
            ActionDisabled = "#A1A1AA",
            ActionDisabledBackground = "#F4F4F5",
            LinesDefault = "#E4E4E7",
            LinesInputs = "#8A8A93",
            TableLines = "#E4E4E7",
            TableStriped = "#FAFAFA",
            TableHover = "#F4F4F5",
            Divider = "#E4E4E7",
            DividerLight = "#F4F4F5",
            Skeleton = "#F4F4F5",
            HoverOpacity = 0.06,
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
            Info = "#60A5FA",
            InfoContrastText = "#09090B",
            Success = "#4ADE80",
            SuccessContrastText = "#09090B",
            Warning = "#FBBF24",
            WarningContrastText = "#09090B",
            Error = "#F87171",
            ErrorContrastText = "#09090B",
            Dark = "#27272A",
            Black = "#09090B",
            White = "#FFFFFF",
            Background = "#0F0F11",
            BackgroundGray = "#18181B",
            Surface = DarkSurface,
            AppbarBackground = DarkSurface,
            AppbarText = "#F4F4F5",
            DrawerBackground = "#0F0F11",
            DrawerText = "#D4D4D8",
            DrawerIcon = "#A1A1AA",
            TextPrimary = "#F4F4F5",
            TextSecondary = "#A1A1AA",
            TextDisabled = "#52525B",
            ActionDefault = "#A1A1AA",
            ActionDisabled = "#52525B",
            ActionDisabledBackground = "#27272A",
            LinesDefault = "#27272A",
            LinesInputs = "#71717A",
            TableLines = "#27272A",
            TableStriped = "#141416",
            TableHover = "#202024",
            Divider = "#27272A",
            DividerLight = "#1F1F23",
            Skeleton = "#27272A",
            OverlayDark = "rgba(0,0,0,0.6)",
            HoverOpacity = 0.08,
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
}
