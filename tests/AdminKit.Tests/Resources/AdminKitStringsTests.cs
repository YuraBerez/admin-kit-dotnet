using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Resources;

public sealed partial class AdminKitStringsTests
{
    private static readonly ResourceManager Resources = new("AdminKit.Resources.AdminKitStrings", typeof(AdminKitStrings).Assembly);

    [Fact]
    public void Every_key_has_a_value()
    {
        var entries = Entries();

        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.False(string.IsNullOrWhiteSpace(e.Value), $"Key '{e.Key}' has no value."));
    }

    [Fact]
    public void Every_key_used_in_a_razor_file_exists()
    {
        var keys = Entries().Keys.ToHashSet(StringComparer.Ordinal);

        var used = RazorFiles().SelectMany(f => UsedKey().Matches(File.ReadAllText(f)).Select(m => (File: f, Key: m.Groups[1].Value))).ToList();

        Assert.NotEmpty(used);
        Assert.All(used, u => Assert.True(keys.Contains(u.Key), $"{Path.GetFileName(u.File)}: key '{u.Key}' is not in AdminKitStrings.resx."));
    }

    [Fact]
    public void No_razor_file_has_literal_text()
    {
        var offenders = RazorFiles()
            .SelectMany(f => LiteralText(File.ReadAllText(f)).Select(t => $"{Path.GetFileName(f)}: \"{t}\""))
            .ToList();

        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Translations")]
    public void A_host_resources_path_and_culture_still_give_the_English_string(string hostResourcesPath)
    {
        // The host's ResourcesPath is global; ResourceLocation and RootNamespace keep the AdminKit lookup.
        var factory = new ResourceManagerStringLocalizerFactory(
            Options.Create(new LocalizationOptions { ResourcesPath = hostResourcesPath }), NullLoggerFactory.Instance);
        var localizer = factory.Create(typeof(AdminKitStrings));

        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("uk");
        try
        {
            var value = localizer["Dashboard"];
            Assert.False(value.ResourceNotFound);
            Assert.Equal("Dashboard", value.Value);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static Dictionary<string, string?> Entries() =>
        Resources.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => e.Value as string, StringComparer.Ordinal);

    private static string[] RazorFiles()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AdminKit.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var files = Directory.GetFiles(Path.Combine(directory.FullName, "src", "AdminKit"), "*.razor", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        return files;
    }

    // Text between tags after comments, directive lines, the @code block, attribute values, Razor control flow and
    // Razor expressions are removed. Symbols are allowed; a letter is literal UI text.
    private static IEnumerable<string> LiteralText(string razor)
    {
        var markup = Directive().Replace(Comment().Replace(razor, string.Empty), string.Empty);
        var code = markup.IndexOf("@code", StringComparison.Ordinal);
        if (code >= 0)
        {
            markup = markup[..code];
        }

        markup = AttributeValue().Replace(markup, "\"\"");
        foreach (Match text in TextNode().Matches(markup))
        {
            var value = Expression().Replace(ControlFlow().Replace(text.Groups[1].Value, string.Empty), string.Empty).Trim();
            if (value.Any(char.IsLetter))
            {
                yield return value;
            }
        }
    }

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"^@(using|inject|namespace|attribute|page|layout|inherits|implements|typeparam)\b.*$", RegexOptions.Multiline)]
    private static partial Regex Directive();

    [GeneratedRegex("\"[^\"]*\"")]
    private static partial Regex AttributeValue();

    [GeneratedRegex(">([^<]*)<")]
    private static partial Regex TextNode();

    [GeneratedRegex(@"@?\b(if|else|foreach|for|while|switch)\b\s*(\([^)]*\))?")]
    private static partial Regex ControlFlow();

    [GeneratedRegex(@"@(\([^)]*\)|[\w.]+(\[[^\]]*\])?(\([^)]*\))?)")]
    private static partial Regex Expression();

    [GeneratedRegex(@"L\[""(\w+)""")]
    private static partial Regex UsedKey();
}
