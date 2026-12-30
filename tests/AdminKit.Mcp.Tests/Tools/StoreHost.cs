using System.Text.Json;
using AdminKit.Mcp.Tests.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>A host with the shop and store entities and their rows, for the read tool tests.</summary>
internal static class StoreHost
{
    public static readonly DateTimeOffset Start = new(2026, 12, 30, 10, 0, 30, TimeSpan.Zero);

    public const string CardMarker = "4111-CARD-MARKER";
    public const string SecretMarker = "order-secret-marker";
    public const string CostMarker = "777.25";

    /// <summary>Starts the host and adds the rows: customer 1, orders 1 to <paramref name="orders"/>, 30 lines and 2 notes and 1 tag on order 1, 3 shipments.</summary>
    public static async Task<McpHost> StartAsync(int orders = 3, Action<AdminMcpOptions>? mcp = null, ManualTime? time = null, bool realTokens = false, Action<IServiceCollection>? services = null)
    {
        var host = await McpHost.StartAsync(
            admin: k => k.AddShop().AddStore(),
            mcp: m =>
            {
                Store.Options(m);
                mcp?.Invoke(m);
            },
            realTokens: realTokens,
            services: s =>
            {
                s.AddSingleton<TimeProvider>(time ?? new ManualTime(Start));
                services?.Invoke(s);
            });
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        await db.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>().CreateTablesAsync();
        db.Customers.Add(new Customer { Id = 1, Name = "Ada", Email = "ada@example.com", CardNumber = CardMarker });
        db.Tags.Add(new Tag { Id = 1, Label = "tag-label-marker" });
        for (var i = 1; i <= orders; i++)
        {
            var order = new Order
            {
                Id = i,
                Number = $"A-{i}",
                Total = 10.5 * i,
                Status = (OrderStatus)(i % 3),
                PlacedAt = new DateTime(2026, 12, i, 8, 30, 0, DateTimeKind.Utc),
                Day = new DateOnly(2026, 12, i),
                At = new TimeOnly(9, 15, 30),
                Code = Guid.Parse($"00000000-0000-0000-0000-{i:000000000000}"),
                Paid = i % 2 == 0,
                Note = i == 1 ? new string('n', 20_000) : "short",
                Secret = SecretMarker + i,
                Version = 7,
                CustomerId = 1,
                TagId = 1,
            };
            if (i == 1)
            {
                order.Lines.AddRange(Enumerable.Range(1, 30).Select(n => new OrderLine { Sku = $"SKU-{n}", Quantity = n, CostPrice = 777.25 }));
                order.Notes.AddRange([new OrderNote { Text = "note one" }, new OrderNote { Text = "note two" }]);
                order.Tags.Add(new Tag { Label = "child-tag" });
            }

            db.Orders.Add(order);
        }

        db.Shipments.AddRange(
            new Shipment { Id = 1, Code = "S-3", CustomerId = 1 },
            new Shipment { Id = 2, Code = "S-1", CustomerId = 1 },
            new Shipment { Id = 3, Code = "S-2", CustomerId = 1 });
        db.Products.Add(new Product { Name = "Lamp", Secret = "product-secret" });
        await db.SaveChangesAsync();
        return host;
    }

    /// <summary>Calls a tool; the result and its structured content.</summary>
    public static Task<(CallToolResult Result, JsonElement Json)> CallAsync(McpClient client, string tool, Dictionary<string, object?>? args = null) =>
        TestTools.CallAsync(client, tool, args);

    /// <summary>The data of a successful call; fails with the JSON of an error.</summary>
    public static async Task<JsonElement> DataAsync(McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var (result, json) = await CallAsync(client, tool, args);
        Assert.False(result.IsError ?? false, json.GetRawText());
        return json.GetProperty("data");
    }

    /// <summary>The error of a call.</summary>
    public static async Task<JsonElement> ErrorAsync(McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var (result, json) = await CallAsync(client, tool, args);
        Assert.True(result.IsError, json.GetRawText());
        return json.GetProperty("error");
    }

    /// <summary>Signs the test token in as a new admin with these permissions (no role when empty).</summary>
    public static async Task AsAdminAsync(McpHost host, params string[] permissions) =>
        host.Probe.AdminId = await TokenWorld.AdminAsync(host.Services, $"admin-{Guid.NewGuid():N}@example.com", permissions);

    /// <summary>The used rows of the test token for the entity.</summary>
    public static int Used(McpHost host, string entity) =>
        host.Services.GetRequiredService<AdminKit.Mcp.Pipeline.McpRowBudget>().Used(host.Probe.TokenId, entity);

    /// <summary>Writes the aggregates of the minute.</summary>
    public static async Task FlushAsync(McpHost host, ManualTime time)
    {
        time.Advance(TimeSpan.FromMinutes(1));
        await host.Services.GetRequiredService<AdminKit.Mcp.Pipeline.McpAuditFlusher>().FlushAsync(all: false, CancellationToken.None);
    }

    /// <summary>Every audit row as text, for the marker checks.</summary>
    public static async Task<string> AllAuditAsync(McpHost host)
    {
        await using var db = await host.Services.GetRequiredService<Data.AdminDbContextFactory>().CreateAsync();
        var rows = await db.AuditEntries.AsNoTracking().ToListAsync();
        return string.Join("\n", rows.Select(r => $"{r.Action} {r.TargetId} {r.Reason} {r.Before} {r.After}"));
    }
}

/// <summary>A database re-check that passes every token.</summary>
internal sealed class PassingCheck : Tokens.IMcpTokenCheck
{
    public Task<Tokens.McpTokenRefusal?> CheckAsync(System.Security.Claims.ClaimsPrincipal user, Tokens.McpTokenUse use, CancellationToken cancellationToken) =>
        Task.FromResult<Tokens.McpTokenRefusal?>(null);
}
