namespace AdminKit.Mcp.Tests;

/// <summary>A customer: its card number is sensitive.</summary>
public sealed class Customer
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Email { get; set; }

    public string? CardNumber { get; set; }
}

/// <summary>The status of an order.</summary>
public enum OrderStatus
{
    New = 0,
    Paid = 1,
    Shipped = 2,
}

/// <summary>An order with every kind of value, references and child tables.</summary>
public sealed class Order
{
    public int Id { get; set; }

    public string Number { get; set; } = string.Empty;

    public double Total { get; set; }

    public OrderStatus Status { get; set; }

    public DateTime PlacedAt { get; set; }

    public DateOnly Day { get; set; }

    public TimeOnly At { get; set; }

    public Guid Code { get; set; }

    public bool Paid { get; set; }

    public string? Note { get; set; }

    public string? Secret { get; set; }

    public long Version { get; set; }

    public int CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public int? TagId { get; set; }

    public Tag? Tag { get; set; }

    public List<OrderLine> Lines { get; set; } = [];

    public List<OrderNote> Notes { get; set; } = [];

    public List<Tag> Tags { get; set; } = [];

    /// <summary>Host code: not mapped and not an auto-property.</summary>
    public string Summary => Number + " " + Secret;

    public override string ToString() => Number + " " + Secret;
}

/// <summary>A line of an order: its cost price is sensitive.</summary>
public sealed class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public string Sku { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public double CostPrice { get; set; }
}

/// <summary>A note of an order: a child type that is not registered.</summary>
public sealed class OrderNote
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public string Text { get; set; } = string.Empty;
}

/// <summary>A tag: registered and excluded from MCP.</summary>
public sealed class Tag
{
    public int Id { get; set; }

    public string Label { get; set; } = string.Empty;
}

/// <summary>A shipment whose search, default sort and title read a sensitive member of another entity.</summary>
public sealed class Shipment
{
    public int Id { get; set; }

    public string Code { get; set; } = string.Empty;

    public int CustomerId { get; set; }

    public Customer? Customer { get; set; }
}

/// <summary>The store registrations of the read tool tests.</summary>
internal static class Store
{
    /// <summary>Registers customers, orders, lines, tags and shipments.</summary>
    public static AdminKitBuilder AddStore(this AdminKitBuilder kit) => kit
        .AddEntity<ShopDb, Customer>("customers", e =>
        {
            e.DisplayName = "Customers";
            e.Title(c => c.Name);
            e.Column(c => c.Name).Search();
            e.Column(c => c.Email);
            e.Field(c => c.Name);
            e.Field(c => c.CardNumber).Sensitive();
        })
        .AddEntity<ShopDb, Order>("orders", e =>
        {
            e.DisplayName = "Orders";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update | AdminEntityOperations.Export;
            e.Title(o => o.Number);
            e.Column(o => o.Number).Search().Sort();
            e.Column(o => o.Total).Sort().Filter(AdminFilterKind.Range);
            e.Column(o => o.Status).Filter();
            e.Column(o => o.PlacedAt).Sort().DefaultSort(descending: true).Filter();
            e.Column(o => o.Paid).Filter();
            e.Column(o => o.Code).Filter();
            e.Column(o => o.CustomerId);
            e.Column("customer_card", o => o.Customer!.CardNumber);
            e.Column("tag_label", o => o.Tag!.Label);
            e.Column("summary", o => o.Summary);
            e.Column(o => o.Secret);
            e.Sensitive(o => o.Secret);
            e.Field(o => o.Number).MaxLength(40).Required();
            e.Field(o => o.Total);
            e.Field(o => o.Status);
            e.Field(o => o.PlacedAt);
            e.Field(o => o.Day);
            e.Field(o => o.At);
            e.Field(o => o.Note);
            e.Field(o => o.Secret);
            e.Field("customer_card", o => o.Customer!.CardNumber);
            e.Field(o => o.CustomerId).Reference<Customer>(c => c.Name);
            e.Field(o => o.TagId).Reference<Tag>(t => t.Label);
            e.Children(o => o.Lines, c =>
            {
                c.Column(l => l.Sku);
                c.Column(l => l.Quantity);
                c.Column(l => l.CostPrice);
            });
            e.Children(o => o.Notes, c => c.Column(n => n.Text));
            e.Children(o => o.Tags, c => c.Column(t => t.Label));
        })
        .AddEntity<ShopDb, OrderLine>("lines", e =>
        {
            e.DisplayName = "Lines";
            e.Column(l => l.Sku);
            e.Column(l => l.Quantity);
            e.Column(l => l.CostPrice);
            e.Sensitive(l => l.CostPrice);
        })
        .AddEntity<ShopDb, Tag>("tags", e =>
        {
            e.DisplayName = "Tags";
            e.Column(t => t.Label);
        })
        .AddEntity<ShopDb, Shipment>("shipments", e =>
        {
            e.DisplayName = "Shipments";
            e.Count = AdminEntityCount.None;
            e.Title(s => s.Customer!.CardNumber);
            e.Column(s => s.Code).Sort();
            e.Column("customer_card", s => s.Customer!.CardNumber).Search().Sort().DefaultSort();
        });

    /// <summary>The MCP options of the store: tags are excluded; orders allow update and reveal.</summary>
    public static void Options(AdminMcpOptions m)
    {
        m.ExcludeEntity("tags");
        m.Entity("orders", e => e.AllowUpdate().RevealSensitive());
        m.Entity("products", e => e.AllowCreate().AllowUpdate().RevealSensitive());
    }
}
