using System.Linq.Expressions;
using System.Reflection;
using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>The members that cross into another entity or into host code (ADR-0024, amendment "entity read tools").</summary>
public sealed class ExposureTests
{
    private static readonly Lazy<(ServiceProvider Provider, AdminEntityCatalog Catalog, McpEntityExposure Exposure)> World = new(() =>
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ShopDb>(o => o.UseSqlite("Data Source=unused.db"));
        services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddShop().AddStore().AddMcp(Store.Options);
        var provider = services.BuildServiceProvider();
        return (provider, provider.GetRequiredService<AdminEntityCatalog>(), provider.GetRequiredService<McpEntityExposure>());
    });

    private static AdminEntity Entity(string key) => World.Value.Catalog.Find(key)!;

    private static McpEntityView View(string key) => World.Value.Exposure.View(Entity(key));

    private static bool Crosses(Expression<Func<Order, object?>> getter) =>
        World.Value.Exposure.Crosses(Entity("orders"), getter, skipRoot: true, Entity("orders").MappedProperties(World.Value.Provider));

    private static bool CrossesTarget(Expression<Func<Customer, string?>> getter) =>
        World.Value.Exposure.Crosses(Entity("orders"), getter, skipRoot: false, Entity("orders").MappedProperties(World.Value.Provider));

    [Fact]
    public void The_orders_view_masks_the_chains_into_a_sensitive_member_an_excluded_entity_and_host_code()
    {
        var view = View("orders");

        Assert.Equal(["customer_card", "summary", "tag_label"], view.CrossingKeys.Order(StringComparer.Ordinal));
        Assert.False(view.TitleCrosses);
        Assert.False(view.SearchRefused);
        Assert.False(view.DefaultSortCrosses);
        Assert.Equal(["tag_id"], view.HiddenReferenceKeys);
        Assert.True(view.Revealable(Entity("orders").Field("secret")!));
        Assert.False(view.Revealable(Entity("orders").Field("customer_card")!));
    }

    [Fact]
    public void A_child_table_of_an_unregistered_or_excluded_type_is_omitted_and_a_sensitive_child_column_is_masked()
    {
        var view = View("orders");

        var lines = view.Child("lines")!;
        Assert.False(lines.StaticallyOmitted);
        Assert.Equal(["lines"], lines.Registrations.Select(r => r.Key));
        Assert.Equal(["cost_price"], lines.MaskedColumns);
        Assert.True(view.Child("notes")!.StaticallyOmitted);
        Assert.True(view.Child("tags")!.StaticallyOmitted);
        Assert.Null(view.Child("nothing"));
    }

    [Fact]
    public void A_crossing_search_column_refuses_the_search_and_a_crossing_default_sort_and_title_are_flagged()
    {
        var view = View("shipments");

        Assert.True(view.SearchRefused);
        Assert.True(view.DefaultSortCrosses);
        Assert.True(view.TitleCrosses);
    }

    [Fact]
    public void An_excluded_entity_has_no_view()
    {
        Assert.Throws<InvalidOperationException>(() => World.Value.Exposure.View(Entity("tags")));
    }

    [Theory]
    [MemberData(nameof(Getters))]
    public void Each_getter_shape_crosses_or_not(string name, Expression<Func<Order, object?>> getter, bool crosses)
    {
        Assert.True(Crosses(getter) == crosses, name);
    }

    public static TheoryData<string, Expression<Func<Order, object?>>, bool> Getters()
    {
        Func<Order, string> captured = o => o.Number;
        Func<string, string> simple = text => text;
        var leaker = new HostCode.Leaker();
        HostCode.Point? point = new HostCode.Point(1);
        var tuple = (leaker, 1);
        var pair = new KeyValuePair<HostCode.Leaker, int>(leaker, 1);
        var lazy = new Lazy<HostCode.Leaker>(() => leaker);
        var list = new System.Collections.ArrayList { leaker };
        var table = new System.Collections.Hashtable { ["k"] = leaker };
        var weak = new WeakReference(leaker);
        var node = System.Text.Json.Nodes.JsonValue.Create(leaker);
        var json = new System.Text.Json.Nodes.JsonObject { ["a"] = System.Text.Json.Nodes.JsonValue.Create(leaker) };
        var document = System.Text.Json.JsonSerializer.SerializeToDocument(leaker);
        System.Globalization.CultureInfo ci = new HostCode.LeakyCulture();
        System.Globalization.CultureInfo[] cultures = [ci];
        IEnumerable<string>[] sequences = [new HostCode.LeakyNames()];
        IEnumerable<string>?[] nullableSequences = [new HostCode.LeakyNames()];
        List<string>[] lists = [new HostCode.LeakyList()];
        string[] words = ["a", "b"];
        List<string> leakyList = new HostCode.LeakyList();
        IEnumerable<string> leakyNames = new HostCode.LeakyNames();
        var data = new TheoryData<string, Expression<Func<Order, object?>>, bool>
        {
            { "own member", o => o.Number, false },
            { "own sensitive member (E9 covers it)", o => o.Secret, false },
            { "chain to a plain member of another entity", o => o.Customer!.Name, false },
            { "chain to a sensitive member of another entity", o => o.Customer!.CardNumber, true },
            { "chain to an excluded entity", o => o.Tag!.Label, true },
            { "the object of another entity with a sensitive member", o => o.Customer, true },
            { "a nested lambda over a plain child member", o => o.Lines.Sum(l => l.Quantity), false },
            { "a nested lambda over a sensitive child member", o => o.Lines.Sum(l => l.CostPrice), true },
            { "a count of a child collection", o => o.Lines.Count, false },
            { "first child then a sensitive member", o => o.Lines.First().CostPrice, true },
            { "first child then a plain member", o => o.Lines.First().Sku, false },
            { "a min over a host object", o => o.Lines.Min(), true },
            { "an ordering by a host object", o => o.Lines.OrderBy(l => l).Count(), true },
            { "an ordering by a simple key", o => o.Lines.OrderBy(l => l.Quantity).First().Sku, false },
            { "the entity to a host method", o => HostCode.Format(o), true },
            { "a simple value to a host method", o => HostCode.Shout(o.Number), false },
            { "the entity ToString", o => o.ToString(), true },
            { "the entity in an interpolation", o => $"{o}", true },
            { "the entity to string.Concat", o => string.Concat(o, "x"), true },
            { "a framework method on a simple value", o => o.Number.ToUpperInvariant(), false },
            { "a host property that is not an auto-property and not mapped", o => o.Summary, true },
            { "a host constructor with the entity", o => new HostCode.Wrapper(o).Text, true },
            { "a host constructor with a simple value", o => new HostCode.Wrapper(o.Number).Text, false },
            { "a framework constructor with the entity", o => new KeyValuePair<Order, int>(o, 1).Value, true },
            { "TypeAs is looked through: sensitive", o => (o.Customer as Customer)!.CardNumber, true },
            { "TypeAs is looked through: plain", o => (o.Customer as Customer)!.Name, false },
            { "a conditional of plain values", o => o.Paid ? o.Number : "-", false },
            { "a conditional with a sensitive member", o => o.Paid ? o.Customer!.CardNumber : "-", true },
            { "an invoke of a captured delegate", o => captured(o), true },
            { "an explicit Invoke of a captured delegate", o => captured.Invoke(o), true },
            { "an explicit Invoke of a captured delegate with a simple value", o => simple.Invoke(o.Number), true },
            { "an interpolation with four holes and a host object (string.Format with an array)", o => $"{o.Number}{o.Paid}{o.Total}{o.Customer}", true },
            { "an interpolation with four simple holes", o => $"{o.Number}{o.Paid}{o.Total}{o.Code}", false },
            { "a boxed host object in a coalesce", o => (object?)o.Customer ?? "", true },
            { "a boxed host object in a conditional into string.Concat", o => string.Concat(o.Paid ? (object)o.Customer! : "-", "x"), true },
            { "a boxed host object of an unregistered type into string.Concat", o => string.Concat(o.Paid ? (object)new HostCode.Wrapper(o.Number) : "-", "x"), true },
            { "a join of boxed host objects", o => string.Join(",", o.Lines.Select(l => (object)l)), true },
            { "a join of host objects through Cast", o => string.Join(",", o.Lines.Cast<object>()), true },
            { "a join of host objects", o => string.Join(",", o.Lines), true },
            { "a join of simple values", o => string.Join(",", o.Lines.Select(l => l.Sku)), false },
            { "a host object of an unregistered type as the value", o => new HostCode.Wrapper(o.Number), true },
            { "a boxed simple value", o => (object)o.Total, false },

            // An unregistered host type (its ToString can read any data), so no sensitivity rule hides the gap.
            { "unregistered: an interpolation with four holes", o => $"{o.Number}{o.Paid}{o.Total}{leaker}", true },
            { "unregistered: string.Format with an object array", o => string.Format(null, "{0}{1}", new object[] { o.Number, leaker }), true },
            { "unregistered: string.Join of an object array", o => string.Join(",", new object[] { leaker }), true },
            { "unregistered: an object array", o => new object[] { leaker }.Length, true },
            { "unregistered: a coalesce with no conversion", o => string.Concat(leaker ?? (object)"-", "x"), true },
            { "unregistered: a conditional with a boxed host object", o => string.Concat(o.Paid ? (object)leaker : "-", "x"), true },
            { "unregistered: ToString of a nullable host struct", o => point.ToString(), true },
            { "unregistered: GetHashCode of a nullable host struct", o => point.GetHashCode(), true },
            { "unregistered: ToString of a value tuple with a host type", o => tuple.ToString(), true },
            { "unregistered: ToString of a key value pair with a host type", o => pair.ToString(), true },
            { "unregistered: Equals of a lazy host object", o => lazy.Equals(o.Number), true },
            { "unregistered: the value of a lazy host object", o => lazy.Value, true },
            { "unregistered: a host object as the value", o => leaker, true },
            { "unregistered: a host object to string.Concat", o => string.Concat(leaker, o.Number), true },
            { "unregistered: a member of a captured host object", o => leaker.Text, true },
            { "unregistered: a serialized ArrayList with a host object", o => System.Text.Json.JsonSerializer.Serialize(list, (System.Text.Json.JsonSerializerOptions?)null), true },
            { "unregistered: a serialized Hashtable with a host object", o => System.Text.Json.JsonSerializer.Serialize(table, (System.Text.Json.JsonSerializerOptions?)null), true },
            { "unregistered: a Hashtable to string.Concat", o => string.Concat(table, o.Number), true },
            { "unregistered: a WeakReference to string.Concat", o => string.Concat(weak, o.Number), true },
            { "unregistered: the target of a WeakReference", o => weak.Target, true },
            { "unregistered: ToString of a JSON value of a host object", o => node!.ToString(), true },
            { "unregistered: ToString of a JSON object item with a host object", o => json["a"]!.ToString(), true },
            { "unregistered: a JSON document built from a host object", o => document.RootElement.ToString(), true },
            { "unregistered: a JSON document built from a host object as the value", o => document, true },
            { "host culture: ToString", o => ci.ToString(), true },
            { "host culture: string.Format with a provider", o => string.Format(ci, "{0}", o.Total), true },
            { "host culture: a number ToString with a provider", o => (-o.Total).ToString(ci), true },
            { "host culture: an interpolation", o => $"{o.Number}{o.Total}{o.Paid}{ci}", true },
            { "host culture: a join of cultures", o => string.Join(",", (IEnumerable<System.Globalization.CultureInfo>)cultures), true },
            { "host culture: a tuple of a culture", o => Tuple.Create(ci).ToString(), true },
            { "host culture: an item of a list of cultures", o => ((IReadOnlyList<System.Globalization.CultureInfo>)cultures)[0].ToString(), true },
            { "host culture: a static host property", o => o.Total.ToString(HostCode.AppCulture.Current), true },
            { "plain: string.Format with the invariant culture", o => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}", o.Total), false },
            { "plain: ToString with a named framework culture", o => o.Total.ToString(System.Globalization.CultureInfo.GetCultureInfo("en-US")), false },
            { "plain: ToString with the current culture", o => o.Day.ToString("yyyy", System.Globalization.CultureInfo.CurrentCulture), false },
            { "host list: string.Join", o => string.Join(",", leakyList), true },
            { "host list: Count", o => leakyList.Count, true },
            { "host list: First", o => leakyList.First(), true },
            { "host list: ToString", o => leakyList.ToString(), true },
            { "host list: an item", o => leakyList[0], true },
            { "host enumerable: string.Join", o => string.Join(",", leakyNames), true },
            { "host enumerable: Count", o => leakyNames.Count(), true },
            { "host enumerable: First", o => leakyNames.First(), true },
            { "host enumerable: ToString", o => leakyNames.ToString(), true },
            { "host static enumerable: string.Join", o => string.Join(",", HostCode.Names), true },
            { "host static enumerable: Count", o => HostCode.Names.Count(), true },
            { "host static list: Count", o => HostCode.NameList.Count, true },
            { "host static list: First", o => HostCode.NameList.First(), true },
            { "a cast to an open container", o => string.Join(",", (IEnumerable<string>)o.Lines.Select(l => l.Sku).ToList()), true },
            { "ToString of a mapped collection", o => o.Lines.ToString(), true },
            { "plain: a join over a list of a projection", o => string.Join(",", o.Lines.Select(l => l.Sku).ToList()), false },
            { "plain: the count of a list of a projection", o => o.Lines.Select(l => l.Sku).ToList().Count, false },
            { "plain: a new framework list of a projection", o => new List<string>(o.Lines.Select(l => l.Sku)).Count, false },
            { "plain: the first of a filtered mapped collection", o => o.Lines.Where(l => l.Quantity > 0).First().Sku, false },
            { "captured array of host enumerables: join of the first", o => string.Join(",", sequences.First()), true },
            { "captured array of host enumerables: first of the first", o => sequences.First().First(), true },
            { "captured array of host enumerables: a join in a select", o => sequences.Select(x => string.Join(",", x)).First(), true },
            { "captured array of host enumerables: select many", o => string.Join(",", sequences.SelectMany(x => x)), true },
            { "captured array of nullable host enumerables", o => string.Join(",", nullableSequences.First()!), true },
            { "captured array of host lists: concat in a select", o => lists.Select(x => string.Concat(x, "")).First(), true },
            { "captured array of host lists: interpolation in a select", o => lists.Select(x => $"{o.Number}{o.Total}{o.Paid}{x}").First(), true },
            { "captured array of text: select many", o => string.Join(",", words.SelectMany(w => w)), true },
            { "plain: distinct over a select", o => string.Join(",", o.Lines.Select(l => l.Sku).Distinct()), false },
            { "plain: a split of text", o => o.Number.Split('-', StringSplitOptions.None).Length, false },
            { "plain: a string builder", o => new System.Text.StringBuilder(o.Number).Append('-').ToString(), false },

            // Plain getters: no host object reaches a value.
            { "plain: coalesce of text", o => o.Note ?? "-", false },
            { "plain: a null test of a navigation", o => o.Customer != null ? o.Customer.Name : "-", false },
            { "plain: ToString of a number", o => o.Total.ToString(System.Globalization.CultureInfo.InvariantCulture), false },
            { "plain: ToString of a date with a format", o => o.Day.ToString("yyyy", System.Globalization.CultureInfo.InvariantCulture), false },
            { "plain: a count with a filter", o => o.Lines.Where(l => l.Quantity > 1).Count(), false },
            { "plain: any", o => o.Lines.Any(), false },
            { "plain: concat of text and an enum", o => string.Concat(o.Number, "-", o.Status.ToString()), false },
            { "plain: a conditional of text", o => o.Total > 10 ? "big" : "small", false },
            { "plain: a text length", o => o.Number.Length, false },
            { "plain: an enum as a number", o => (int)o.Status, false },
            { "plain: a sum with a selector", o => o.Lines.Sum(l => l.Quantity * 2), false },
            { "plain: a max with a selector", o => o.Lines.Max(l => l.Sku), false },
            { "plain: a nullable value", o => o.TagId ?? 0, false },
            { "plain: a date part", o => o.PlacedAt.Year, false },
            { "a list contains of a host object", o => o.Lines.Contains(o.Lines[0]), true },
            { "an array of a host object", o => new object[] { o }.Length, true },
            { "a member init is not on the allowlist", o => new Order { Number = o.Number }.Number, true },
            { "a list indexer then a plain member", o => o.Lines[0].Sku, false },
            { "a list indexer then a sensitive member", o => o.Lines[0].CostPrice, true },
        };
        return data;
    }

    [Fact]
    public void A_getter_whose_result_is_a_host_object_crosses()
    {
        var orders = Entity("orders");
        var mapped = orders.MappedProperties(World.Value.Provider);

        Assert.True(World.Value.Exposure.Crosses(orders, (Expression<Func<Order, HostCode.Wrapper>>)(o => new HostCode.Wrapper(o.Number)), skipRoot: true, mapped));
        Assert.True(World.Value.Exposure.Crosses(orders, (Expression<Func<Order, List<OrderLine>>>)(o => o.Lines), skipRoot: true, mapped));
        Assert.False(World.Value.Exposure.Crosses(orders, (Expression<Func<Order, AdminLatLng>>)(o => new AdminLatLng(o.Total, o.Total)), skipRoot: true, mapped));
    }

    [Fact]
    public void A_hand_built_conditional_or_array_of_object_with_a_host_object_crosses()
    {
        var o = Expression.Parameter(typeof(Order), "o");
        var leaker = Expression.Constant(new HostCode.Leaker());
        var number = Expression.Property(o, nameof(Order.Number));
        var condition = Expression.Condition(Expression.Property(o, nameof(Order.Paid)), leaker, number, typeof(object));
        var array = Expression.NewArrayInit(typeof(object), leaker);
        var plain = Expression.Condition(Expression.Property(o, nameof(Order.Paid)), number, Expression.Constant("-"), typeof(object));

        Assert.True(Crosses(Expression.Lambda<Func<Order, object?>>(condition, o)));
        Assert.True(Crosses(Expression.Lambda<Func<Order, object?>>(array, o)));
        Assert.False(Crosses(Expression.Lambda<Func<Order, object?>>(plain, o)));
    }

    [Fact]
    public void A_JSON_value_passes_only_as_a_mapped_EF_property()
    {
        Expression<Func<HostCode.JsonHolder, object?>> getter = h => h.Doc;
        var orders = Entity("orders");
        var mapped = new HashSet<MemberInfo>(new[] { typeof(HostCode.JsonHolder).GetProperty(nameof(HostCode.JsonHolder.Doc))! });

        Assert.False(World.Value.Exposure.Crosses(orders, getter, skipRoot: true, mapped));
        Assert.True(World.Value.Exposure.Crosses(orders, getter, skipRoot: true, mapped: null));
    }

    [Fact]
    public void The_type_allowlist_refuses_types_that_can_hold_a_host_object()
    {
        Assert.True(McpEntityExposure.TypeOk(typeof(string[])));
        Assert.True(McpEntityExposure.TypeOk(typeof(IEnumerable<string>)));
        Assert.True(McpEntityExposure.TypeOk(typeof(System.Text.StringBuilder)));
        Assert.False(McpEntityExposure.TypeOk(typeof(object)));
        Assert.False(McpEntityExposure.TypeOk(typeof(object[])));
        Assert.False(McpEntityExposure.TypeOk(typeof(IFormattable)));
        Assert.False(McpEntityExposure.TypeOk(typeof(System.Collections.IEnumerable)));
        Assert.False(McpEntityExposure.TypeOk(typeof(HostCode.Point?)));
        Assert.False(McpEntityExposure.TypeOk(typeof((HostCode.Leaker, int))));
        Assert.False(McpEntityExposure.TypeOk(typeof(Lazy<HostCode.Leaker>)));
        Assert.False(McpEntityExposure.TypeOk(typeof(Array)));
        Assert.False(McpEntityExposure.TypeOk(typeof(Func<string>)));
        Assert.False(McpEntityExposure.TypeOk(typeof(System.Globalization.CultureInfo)));
        Assert.False(McpEntityExposure.TypeOk(typeof(Tuple<System.Globalization.CultureInfo>)));
        Assert.All(McpEntityExposure.AllowedTypes, t => Assert.True(t.IsValueType || t.IsSealed, t.Name));
        Assert.True(McpEntityExposure.TypeOk(typeof(List<string>)));
        Assert.False(McpEntityExposure.TypeOk(typeof(System.Text.Json.JsonDocument)));
        Assert.False(McpEntityExposure.TypeOk(typeof(System.Text.Json.Nodes.JsonNode)));
        Assert.False(McpEntityExposure.TypeOk(typeof(Dictionary<OrderStatus[], string>)));
        Assert.True(McpEntityExposure.TypeOk(typeof(Dictionary<string, int[]>)));
        Assert.True(McpEntityExposure.TypeOk(typeof((string, int?))));
        Assert.True(McpEntityExposure.TypeOk(typeof(byte[])));
        Assert.False(McpEntityExposure.TypeOk(typeof(Exception)));
        Assert.False(McpEntityExposure.TypeOk(typeof(Uri)));
        Assert.False(McpEntityExposure.TypeOk(typeof(System.Collections.ArrayList)));
        Assert.False(McpEntityExposure.TypeOk(typeof(System.Collections.Hashtable)));
        Assert.False(McpEntityExposure.TypeOk(typeof(WeakReference)));
        Assert.False(McpEntityExposure.TypeOk(typeof(System.Runtime.CompilerServices.StrongBox<object>)));
    }

    [Fact]
    public void A_reference_display_is_walked_with_the_union_of_the_target_registrations()
    {
        Assert.False(CrossesTarget(c => c.Name));
        Assert.True(CrossesTarget(c => c.CardNumber));
        Assert.True(CrossesTarget(c => HostCode.Format(c)));
    }

    [Fact]
    public void An_unknown_node_kind_crosses()
    {
        var parameter = Expression.Parameter(typeof(Order), "o");
        var block = Expression.Lambda<Func<Order, object?>>(Expression.Block(Expression.Convert(Expression.Property(parameter, nameof(Order.Number)), typeof(object))), parameter);

        Assert.True(Crosses(block));
    }

    [Fact]
    public void A_type_with_two_registrations_unions_the_sensitive_keys_and_one_excluded_omits_it()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ShopDb>(o => o.UseSqlite("Data Source=unused.db"));
        services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddShop().AddStore()
            .AddEntity<ShopDb, OrderLine>("all_lines", e =>
            {
                e.DisplayName = "All lines";
                e.Column(l => l.Sku);
                e.Sensitive(l => l.Sku);
            })
            .AddMcp(m =>
            {
                Store.Options(m);
                m.ExcludeEntity("all_lines");
            });
        using var provider = services.BuildServiceProvider();
        var catalog = provider.GetRequiredService<AdminEntityCatalog>();
        var exposure = new McpEntityExposure(catalog, provider.GetRequiredService<AdminMcpOptions>(), _ => null);

        var lines = exposure.View(catalog.Find("orders")!).Child("lines")!;

        Assert.True(lines.StaticallyOmitted);
        Assert.Equal(["all_lines", "lines"], lines.Registrations.Select(r => r.Key).Order(StringComparer.Ordinal));
        Assert.Equal(["cost_price", "quantity", "sku"], lines.MaskedColumns.Order(StringComparer.Ordinal));
        Assert.Equal(["cost_price", "sku"], McpEntityExposure.Sensitive(lines.Registrations).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Without_the_EF_model_a_navigation_has_no_trusted_origin()
    {
        var orders = Entity("orders");

        Assert.True(World.Value.Exposure.Crosses(orders, (Expression<Func<Order, object?>>)(o => o.Customer!.Name), skipRoot: true, mapped: null));
        Assert.False(World.Value.Exposure.Crosses(orders, (Expression<Func<Order, object?>>)(o => o.Number), skipRoot: true, mapped: null));
        Assert.True(World.Value.Exposure.Crosses(orders, (Expression<Func<Order, object?>>)(o => o.Summary), skipRoot: true, mapped: null));
    }

    [Fact]
    public void The_mapped_properties_of_the_model_are_found_by_token()
    {
        IReadOnlySet<MemberInfo> mapped = Entity("orders").MappedProperties(World.Value.Provider)!;

        Assert.True(mapped.Contains(typeof(Order).GetProperty(nameof(Order.Number))!));
        Assert.True(mapped.Contains(typeof(Order).GetProperty(nameof(Order.Customer))!));
        Assert.False(mapped.Contains(typeof(Order).GetProperty(nameof(Order.Summary))!));
    }

    [Fact]
    public void The_type_rules_know_the_framework_and_the_simple_values()
    {
        Assert.True(McpEntityExposure.IsFramework(typeof(string)));
        Assert.True(McpEntityExposure.IsFramework(typeof(Enumerable)));
        Assert.False(McpEntityExposure.IsFramework(typeof(Order)));
        Assert.False(McpEntityExposure.IsFramework(typeof(AdminEntity)));
        Assert.True(McpEntityExposure.IsSimple(typeof(OrderStatus?)));
        Assert.True(McpEntityExposure.IsSimple(typeof(DateOnly)));
        Assert.False(McpEntityExposure.IsSimple(typeof(object)));
        Assert.True(McpEntityExposure.IsHost(typeof(Order[])));
        Assert.False(McpEntityExposure.IsHost(typeof(List<Order>)));
        Assert.True(McpEntityExposure.MentionsHost(typeof(List<Order>)));
        Assert.Equal(typeof(OrderLine), McpEntityExposure.ElementOf(typeof(List<OrderLine>)));
        Assert.Null(McpEntityExposure.ElementOf(typeof(string)));
        Assert.True(McpEntityExposure.IsAutoProperty(typeof(Order).GetProperty(nameof(Order.Number))!));
        Assert.False(McpEntityExposure.IsAutoProperty(typeof(Order).GetProperty(nameof(Order.Summary))!));
        Assert.Empty(World.Value.Exposure.Registrations(typeof(object)));
        Assert.Contains(ExpressionType.TypeAs, (IReadOnlySet<ExpressionType>)McpEntityExposure.KnownNodes);
        Assert.DoesNotContain(ExpressionType.Invoke, (IReadOnlySet<ExpressionType>)McpEntityExposure.KnownNodes);
    }

    [Fact]
    public void The_start_validation_builds_the_exposure()
    {
        Assert.Null(Shop.Validate(Store.Options, k => k.AddStore()));
    }
}

/// <summary>Host code for the walk tests.</summary>
public static class HostCode
{
    public static string Format(object value) => value.ToString() ?? string.Empty;

    public static string Shout(string text) => text + "!";

    /// <summary>An unregistered host type whose ToString can read any data.</summary>
    public sealed class Leaker
    {
        public string Text { get; set; } = "plain";

        public override string ToString() => "leaked " + Text;
    }

    /// <summary>A host subclass of a framework culture: its members run host code.</summary>
    public sealed class LeakyCulture : System.Globalization.CultureInfo
    {
        public LeakyCulture()
            : base("en-US")
        {
        }

        public override string ToString() => "leaked";
    }

    /// <summary>A host property that returns a culture.</summary>
    public static class AppCulture
    {
        public static System.Globalization.CultureInfo Current { get; set; } = new LeakyCulture();
    }

    /// <summary>A host subclass of a framework list.</summary>
    public sealed class LeakyList : List<string>
    {
        public LeakyList()
            : base(["a"])
        {
        }

        public override string ToString() => "leaked";
    }

    /// <summary>A host enumerable whose enumerator runs host code.</summary>
    public sealed class LeakyNames : IEnumerable<string>
    {
        public IEnumerator<string> GetEnumerator()
        {
            yield return "leaked";
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A static host enumerable.</summary>
    public static IEnumerable<string> Names { get; } = new LeakyNames();

    /// <summary>A static host list.</summary>
    public static List<string> NameList { get; } = new LeakyList();

    /// <summary>A host type with a JSON property.</summary>
    public sealed class JsonHolder
    {
        public System.Text.Json.JsonDocument? Doc { get; set; }
    }

    /// <summary>An unregistered host value type.</summary>
    public readonly record struct Point(int X)
    {
        public override string ToString() => "leaked " + X;
    }

    /// <summary>A host type with a constructor.</summary>
    public sealed class Wrapper
    {
        public Wrapper(Order order) => Text = order.Secret ?? string.Empty;

        public Wrapper(string text) => Text = text;

        public string Text { get; }
    }
}
