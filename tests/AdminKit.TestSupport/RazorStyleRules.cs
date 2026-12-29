using System.Text.RegularExpressions;

namespace AdminKit.TestSupport;

/// <summary>
/// The "no MudBlazor layout" rule, checked on the razor source of one package. Linked into the test projects of the
/// pages packages (not a project of its own), so all of them share one list and cannot drift.
/// </summary>
internal static partial class RazorStyleRules
{
    // Spacing (ma-auto, mx-auto, mt-n2, pa-0, mb-4), display and alignment helpers.
    [GeneratedRegex(@"^(m|p)[atrblxy]?-(n?\d+|auto)$|^(d-(none|flex|inline|block|sm-\w+|md-\w+)|align-\w+|justify-\w+|flex-\w+)$")]
    private static partial Regex Utility();

    [GeneratedRegex(@"^mud-(grid|paper|item)(-|$)")]
    private static partial Regex MudLayout();

    [GeneratedRegex(@"<Mud(Grid|Item|Paper|Button)\b")]
    private static partial Regex MudTag();

    [GeneratedRegex(@"\bClass\s*=\s*(""([^""]*)""|'([^']*)')")]
    private static partial Regex ClassAttribute();

    /// <summary>Every offence in the razor files of <paramref name="package"/> (for example "AdminKit.Files"), as "file: what".</summary>
    public static IReadOnlyList<string> Offenders(string package)
    {
        var root = FindSourceRoot(package);
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.razor", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                              && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetRelativePath(root, file);
            foreach (Match tag in MudTag().Matches(text))
            {
                found.Add($"{name}: {tag.Value}");
            }

            foreach (Match attribute in ClassAttribute().Matches(text))
            {
                var value = attribute.Groups[2].Success ? attribute.Groups[2].Value : attribute.Groups[3].Value;
                foreach (var token in value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (Utility().IsMatch(token) || MudLayout().IsMatch(token))
                    {
                        found.Add($"{name}: class {token}");
                    }
                }
            }
        }

        return found.Distinct().ToList();
    }

    private static string FindSourceRoot(string package)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", package);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException($"src/{package} was not found above {AppContext.BaseDirectory}.");
    }
}
