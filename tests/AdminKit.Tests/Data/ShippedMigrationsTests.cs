using System.Security.Cryptography;

namespace AdminKit.Tests.Data;

/// <summary>
/// A shipped migration never changes: a database that already ran it would not run it again. The
/// manifest pins the SHA-256 of each migration and designer file of a release (line endings
/// normalized). A new migration is not in the manifest until its release ships; add its lines then.
/// </summary>
public class ShippedMigrationsTests
{
    [Fact]
    public void A_shipped_migration_file_is_not_changed()
    {
        var root = FindRoot();
        var pinned = File.ReadAllLines(Path.Combine(root, "tests", "AdminKit.Tests", "Data", "ShippedMigrations.sha256"))
            .Where(l => l.Length > 0)
            .Select(l => l.Split("  ", 2))
            .ToList();
        Assert.NotEmpty(pinned);

        var changed = new List<string>();
        foreach (var (hash, file) in pinned.Select(p => (p[0], p[1])))
        {
            var path = Path.Combine(root, file);
            if (!File.Exists(path) || Hash(path) != hash)
            {
                changed.Add(file);
            }
        }

        Assert.True(
            changed.Count == 0,
            "A shipped migration must not change (or move or disappear): " + string.Join(", ", changed) +
            ". Add a new migration for the change instead. See the Migrations section of CONTRIBUTING.md.");
    }

    private static string Hash(string path)
    {
        // Bytes, not text: a byte order mark counts. Only CRLF is normalized to LF.
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.Latin1.GetBytes(text)));
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AdminKit.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("AdminKit.slnx not found above the test folder.");
    }
}
