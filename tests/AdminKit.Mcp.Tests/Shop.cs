using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests;

/// <summary>The entity registrations of the tests and a service provider that validates them.</summary>
internal static class Shop
{
    public const AdminEntityOperations Edit = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;

    /// <summary>Registers the six test entities.</summary>
    public static AdminKitBuilder AddShop(this AdminKitBuilder kit) => kit
        .AddEntity<ShopDb, Product>("products", e =>
        {
            e.DisplayName = "Products";
            e.Operations = Edit;
            e.Column(p => p.Name);
            e.Field(p => p.Name);
            e.Field(p => p.Secret).Sensitive();
        })
        .AddEntity<ShopDb, Note>("notes", e =>
        {
            e.DisplayName = "Notes";
            e.Operations = Edit;
            e.Column(n => n.Text);
            e.Field(n => n.Text);
        })
        .AddEntity<ShopDb, Ledger>("ledgers", e =>
        {
            e.DisplayName = "Ledgers";
            e.Operations = Edit;
            e.Column(l => l.Memo);
            e.Field(l => l.Memo);
        })
        .AddEntity<ShopDb, Tagged>("tagged", e =>
        {
            e.DisplayName = "Tagged";
            e.Operations = Edit;
            e.Column(t => t.Name);
            e.Field(t => t.Name);
        })
        .AddEntity<ShopDb, Stamped>("stamped", e =>
        {
            e.DisplayName = "Stamped";
            e.Operations = Edit;
            e.Column(s => s.Name);
            e.Field(s => s.Name);
        })
        .AddEntity<ShopDb, Archived>("archived", e =>
        {
            e.DisplayName = "Archived";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
            e.Column(a => a.Name);
            e.SoftDelete(a => a.DeletedAt, ShopDb.NotDeleted);
        });

    /// <summary>
    /// The start validation of <see cref="AdminKitOptions"/> (with the MCP validator) for a provider with the
    /// test entities; null when it passes.
    /// </summary>
    public static OptionsValidationError? Validate(Action<AdminMcpOptions> mcp, Action<AdminKitBuilder>? more = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ShopDb>(o => o.UseSqlite("Data Source=unused.db"));
        var kit = services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddShop();
        more?.Invoke(kit);
        kit.AddMcp(mcp);
        using var provider = services.BuildServiceProvider();
        try
        {
            _ = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AdminKitOptions>>().Value;
            return null;
        }
        catch (Microsoft.Extensions.Options.OptionsValidationException ex)
        {
            return new OptionsValidationError(ex.Failures.ToList());
        }
    }
}

/// <summary>The failures of one start validation.</summary>
internal sealed record OptionsValidationError(IReadOnlyList<string> Failures)
{
    public IReadOnlyList<string> Mcp => [.. Failures.Where(f => f.StartsWith("AddMcp", StringComparison.Ordinal))];
}
