using AdminKit.Identity.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Identity.Tests;

/// <summary>
/// FindAsync and SearchAsync on a real EF Core Identity store on PostgreSQL: the filter of the type
/// in every read (cross-type IDOR), search, filters, sort, paging and the blocked state
/// (docs/plans/identity.md, sections 5, 6, 9, 11).
/// </summary>
[Collection(PostgresDatabases.Name)]
public sealed class ReadTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly string[] Dated = ["c1", "c2", "c3"];

    private string _cs = string.Empty;
    private IdentityHost _host = null!;

    public async Task InitializeAsync()
    {
        _cs = await postgres.CreateDatabaseAsync();
        _host = Host();
        await _host.SeedAsync<AppDbContext>(Seed.Users);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task The_host_starts()
    {
        Assert.Empty(_host.StartErrors());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Find_returns_the_details_and_the_field_values()
    {
        var alice = await _host.FindAsync("customer", "c1");

        Assert.NotNull(alice);
        Assert.Equal("c1", alice.Id);
        Assert.Equal("alice", alice.DisplayName);
        Assert.Equal("alice@example.com", alice.Email);
        Assert.True(alice.EmailConfirmed);
        Assert.Null(alice.PendingEmail);
        Assert.False(alice.IsBlocked);
        Assert.Equal(Seed.Now.AddDays(-30), alice.CreatedAt);
        Assert.Null(alice.LastSignInAt);
        Assert.False(string.IsNullOrEmpty(alice.Version));
        Assert.Equal("alice", alice.Values["user_name"]);
        Assert.Equal("+15550100", alice.Values["phone_number"]);
        Assert.Equal(true, alice.Values["phone_number_confirmed"]);
        Assert.Equal(true, alice.Values["two_factor_enabled"]);
        Assert.Null(alice.Values["lockout_end"]);
        Assert.Equal(0L, alice.Values["access_failed_count"]);
        Assert.Equal("de", alice.Values["country"]);
        Assert.Equal(7L, alice.Values["score"]); // int widened to long.
    }

    [Fact]
    public async Task Version_is_the_concurrency_stamp()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<TestAppUser>>().FindByIdAsync("c1"))!.ConcurrencyStamp;
        Assert.Equal(stamp, (await _host.FindAsync("customer", "c1"))!.Version);
    }

    [Fact]
    public async Task Find_does_not_return_a_user_of_another_type()
    {
        Assert.Null(await _host.FindAsync("customer", "p1"));
        Assert.Null(await _host.FindAsync("partner", "c1"));
        Assert.NotNull(await _host.FindAsync("partner", "p1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("missing")]
    [InlineData("C1")]
    public async Task Find_returns_null_for_an_unknown_id(string id) => Assert.Null(await _host.FindAsync("customer", id));

    [Fact]
    public async Task Find_returns_null_for_an_id_over_200_characters() =>
        Assert.Null(await _host.FindAsync("customer", new string('c', 201)));

    [Theory]
    [InlineData("ali")] // alice (customer); alina and alice.partner@ are partners.
    [InlineData("alice")]
    [InlineData("p1")] // The exact ID of a partner.
    [InlineData("alice.partner@example.com")]
    [InlineData("bobby")]
    public async Task Search_never_returns_a_user_of_another_type(string text)
    {
        var list = await _host.SearchAsync("customer", new AdminUserQuery { Search = text });
        Assert.DoesNotContain(list.Items, i => i.Id.StartsWith('p'));
    }

    [Fact]
    public async Task The_list_has_only_the_users_of_the_type()
    {
        var customers = await _host.SearchAsync("customer", new AdminUserQuery { PageSize = 100 });
        var partners = await _host.SearchAsync("partner", new AdminUserQuery { PageSize = 100 });

        Assert.Equal(8, customers.TotalCount);
        Assert.All(customers.Items, i => Assert.StartsWith("c", i.Id, StringComparison.Ordinal));
        Assert.Equal(["p1", "p2"], partners.Ids().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_custom_search_cannot_widen_the_type()
    {
        await using var other = _host.Services.CreateAsyncScope();
        var everyone = other.ServiceProvider.GetRequiredService<UserManager<TestAppUser>>().Users;
        await using var host = Host(b => b.AddIdentityUsers<TestAppUser>("wide", u => u.Kind == "customer", o =>
        {
            o.Type.DisplayName = "Wide";
            o.Search = (_, _) => everyone; // Ignores the filtered query.
        }));

        var list = await host.SearchAsync("wide", new AdminUserQuery { Search = "anything", PageSize = 100 });

        Assert.Equal(8, list.TotalCount);
        Assert.DoesNotContain(list.Items, i => i.Id.StartsWith('p'));
    }

    [Fact]
    public async Task A_custom_search_gets_the_trimmed_text()
    {
        string? seen = null;
        await using var host = Host(b => b.AddIdentityUsers<TestAppUser>("custom", u => u.Kind == "customer", o =>
        {
            o.Type.DisplayName = "Custom";
            o.Search = (users, text) =>
            {
                seen = text;
                return users.Where(u => u.Email!.Contains(text));
            };
        }));

        var list = await host.SearchAsync("custom", new AdminUserQuery { Search = "  xclub " });

        Assert.Equal("xclub", seen);
        Assert.Equal(["c7"], list.Ids());
    }

    [Theory]
    [InlineData("ali", "c1")] // User name prefix.
    [InlineData("ALI", "c1")] // Normalized.
    [InlineData("carol@", "c3")] // Email prefix.
    [InlineData("c4", "c4")] // Exact ID.
    [InlineData("100%", "c4")] // % is literal: 100xclub does not match.
    [InlineData("a_b", "c5")] // _ is literal: axb does not match.
    public async Task Search_matches_a_prefix_or_the_id(string text, string id)
    {
        var list = await _host.SearchAsync("customer", new AdminUserQuery { Search = text });
        Assert.Equal([id], list.Ids());
    }

    [Fact]
    public async Task Search_is_a_prefix_not_a_contains()
    {
        var list = await _host.SearchAsync("customer", new AdminUserQuery { Search = "lice" });
        Assert.Empty(list.Items);
    }

    [Fact]
    public async Task A_blocked_user_reads_back_as_blocked_from_postgresql()
    {
        var bob = await _host.FindAsync("customer", "c2");

        Assert.True(bob!.IsBlocked);
        Assert.True((DateTimeOffset)bob.Values["lockout_end"]! >= AdminIdentityUserStore<TestAppUser, string>.BlockedFrom);
    }

    [Fact]
    public async Task A_lockout_after_failed_sign_ins_is_not_a_block()
    {
        var carol = await _host.FindAsync("customer", "c3");

        Assert.False(carol!.IsBlocked);
        Assert.Equal(Seed.Now.AddYears(1), carol.Values["lockout_end"]);
        Assert.Equal(3L, carol.Values["access_failed_count"]);
    }

    [Fact]
    public async Task The_blocked_filter()
    {
        var blocked = await _host.SearchAsync("customer", new AdminUserQuery { Blocked = true });
        var notBlocked = await _host.SearchAsync("customer", new AdminUserQuery { Blocked = false, PageSize = 100 });
        var all = await _host.SearchAsync("customer", new AdminUserQuery { PageSize = 100 });

        Assert.Equal(["c2"], blocked.Ids());
        Assert.True(blocked.Items[0].IsBlocked);
        Assert.Equal(7, notBlocked.TotalCount);
        Assert.Contains("c3", notBlocked.Ids());
        Assert.DoesNotContain("c2", notBlocked.Ids());
        Assert.Equal(8, all.TotalCount);
    }

    [Fact]
    public async Task A_choice_field_filter()
    {
        var list = await _host.SearchAsync("customer", new AdminUserQuery { Filters = new Dictionary<string, object> { ["country"] = "fr" } });
        Assert.Equal(["c3", "c4"], list.Ids().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_boolean_field_filter()
    {
        var confirmed = await _host.SearchAsync("customer", new AdminUserQuery { Filters = new Dictionary<string, object> { ["phone_number_confirmed"] = true } });
        var unconfirmed = await _host.SearchAsync("customer", new AdminUserQuery { Filters = new Dictionary<string, object> { ["phone_number_confirmed"] = false } });

        Assert.Equal(["c1"], confirmed.Ids());
        Assert.Equal(7, unconfirmed.TotalCount);
    }

    [Fact]
    public async Task A_filter_on_a_field_that_is_not_filterable_is_ignored()
    {
        var list = await _host.SearchAsync("customer", new AdminUserQuery { Filters = new Dictionary<string, object> { ["phone_number"] = "+15550100" } });
        Assert.Equal(8, list.TotalCount);
    }

    [Theory]
    [InlineData("display_name", false, new[] { "c1", "c2" })]
    [InlineData("display_name", true, new[] { "c2", "c1" })]
    [InlineData("email", true, new[] { "c2", "c1" })]
    [InlineData(null, false, new[] { "c1", "c2" })]
    [InlineData("unknown", true, new[] { "c1", "c2" })]
    public async Task Sort_by_a_built_in_key(string? sortBy, bool descending, string[] expected)
    {
        var list = await _host.SearchAsync("customer", new AdminUserQuery
        {
            Filters = new Dictionary<string, object> { ["country"] = "de" },
            SortBy = sortBy,
            SortDescending = descending,
        });
        Assert.Equal(expected, list.Ids());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sort_by_created_at(bool descending)
    {
        var ids = (await _host.SearchAsync("customer", new AdminUserQuery { SortBy = "created_at", SortDescending = descending, PageSize = 100 })).Ids().ToList();
        var order = Dated.Select(id => ids.IndexOf(id)).ToList();
        Assert.Equal(descending ? order.OrderDescending() : order.Order(), order);
    }

    [Fact]
    public async Task Sort_by_a_sortable_field()
    {
        var ids = (await _host.SearchAsync("customer", new AdminUserQuery { SortBy = "country", PageSize = 100 })).Ids().ToList();
        Assert.True(Math.Max(ids.IndexOf("c1"), ids.IndexOf("c2")) < Math.Min(ids.IndexOf("c3"), ids.IndexOf("c4")));
    }

    [Fact]
    public async Task Pages_are_stable_with_equal_sort_values()
    {
        var seen = new List<string>();
        AdminUserList page;
        var index = 0;
        do
        {
            page = await _host.SearchAsync("customer", new AdminUserQuery { SortBy = "country", PageSize = 3, PageIndex = index++ });
            Assert.Equal(8, page.TotalCount);
            seen.AddRange(page.Ids());
        }
        while (page.HasMore);

        Assert.Equal(3, index);
        Assert.Equal(8, seen.Count);
        Assert.Equal(8, seen.Distinct().Count());
    }

    [Fact]
    public async Task Page_size_1_and_100()
    {
        var one = await _host.SearchAsync("customer", new AdminUserQuery { PageSize = 1 });
        var hundred = await _host.SearchAsync("customer", new AdminUserQuery { PageSize = 100 });

        Assert.Single(one.Items);
        Assert.True(one.HasMore);
        Assert.Equal(8, hundred.Items.Count);
        Assert.False(hundred.HasMore);
    }

    [Fact]
    public async Task Without_the_count_has_more_comes_from_one_extra_row()
    {
        await using var host = Host(b => b.AddIdentityUsers<TestAppUser>("big", u => u.Kind == "customer", o =>
        {
            o.Type.DisplayName = "Big";
            o.CountTotal = false;
        }));

        var first = await host.SearchAsync("big", new AdminUserQuery { PageSize = 3 });
        var last = await host.SearchAsync("big", new AdminUserQuery { PageSize = 3, PageIndex = 2 });

        Assert.Null(first.TotalCount);
        Assert.Equal(3, first.Items.Count);
        Assert.True(first.HasMore);
        Assert.Equal(2, last.Items.Count);
        Assert.False(last.HasMore);
    }

    [Fact]
    public async Task The_list_has_only_the_list_fields()
    {
        var list = await _host.SearchAsync("customer", new AdminUserQuery { Search = "alice" });
        var alice = Assert.Single(list.Items);

        Assert.Equal(["country", "user_name"], alice.Values.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("alice", alice.DisplayName);
        Assert.Equal("alice@example.com", alice.Email);
        Assert.Equal(Seed.Now.AddDays(-30), alice.CreatedAt);
    }

    [Fact]
    public async Task The_display_name_falls_back_to_the_email()
    {
        Assert.Equal("nameless@example.com", (await _host.FindAsync("customer", "c8"))!.DisplayName);
    }

    [Fact]
    public async Task A_display_name_member_is_also_the_sort()
    {
        await using var host = Host(b => b.AddIdentityUsers<TestAppUser>("by_email", u => u.Kind == "customer", o =>
        {
            o.Type.DisplayName = "By email";
            o.DisplayName = u => u.Email;
        }));

        var list = await host.SearchAsync("by_email", new AdminUserQuery { Filters = new Dictionary<string, object> { ["phone_number_confirmed"] = false }, SortBy = "display_name", PageSize = 100 });

        Assert.Equal("ab@example.com", list.Items[0].DisplayName);
    }

    [Fact]
    public async Task A_computed_display_name_shows_and_the_sort_uses_the_user_name()
    {
        await using var host = Host(b => b.AddIdentityUsers<TestAppUser>("full", u => u.Kind == "customer", o =>
        {
            o.Type.DisplayName = "Full";
            o.DisplayName = u => u.FullName;
        }));

        var list = await host.SearchAsync("full", new AdminUserQuery { Filters = new Dictionary<string, object> { ["phone_number_confirmed"] = false }, SortBy = "display_name", SortDescending = true, PageSize = 100 });

        Assert.Equal("customer:carol", list.Items.Single(i => i.Id == "c3").DisplayName);
        var ids = list.Ids().ToList();
        Assert.True(ids.IndexOf("c3") < ids.IndexOf("c2")); // Sorted by the user name, descending: CAROL before BOB.
    }

    [Fact]
    public async Task A_custom_search_that_returns_null_is_a_store_failure()
    {
        await using var host = Host(b => b.AddIdentityUsers<TestAppUser>("broken", u => u.Kind == "customer", o =>
        {
            o.Type.DisplayName = "Broken";
            o.Search = (_, _) => null!;
        }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.SearchAsync("broken", new AdminUserQuery { Search = "x" }));
        Assert.Contains("The custom Search of the user type 'broken' returned null", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_type_with_a_navigation_filter_reads_only_its_users()
    {
        await using var host = Host(b => b.AddIdentityUsers<TestAppUser>("role_partner", u => u.UserRoles.Any(r => r.RoleId == Seed.PartnerRoleId), o => o.Type.DisplayName = "Role partners"));

        var list = await host.SearchAsync("role_partner", new AdminUserQuery());

        Assert.Empty(host.StartErrors());
        Assert.Equal(["p1", "p2"], list.Ids().Order(StringComparer.Ordinal));
        Assert.NotNull(await host.FindAsync("role_partner", "p1"));
        Assert.Null(await host.FindAsync("role_partner", "c1"));
    }

    [Fact]
    public async Task A_cancelled_token_stops_the_reads()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.WithStoreAsync("customer", s => s.FindAsync("c1", cts.Token)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.WithStoreAsync("customer", s => s.SearchAsync(new AdminUserQuery(), cts.Token)));
    }

    private IdentityHost Host(Action<AdminKitBuilder>? extra = null) =>
        IdentityHost.Create<TestAppUser, IdentityRole, AppDbContext>(_cs, b =>
        {
            b.AddIdentityUsers<TestAppUser>("customer", u => u.Kind == "customer", Seed.Customers)
                .AddIdentityUsers<TestAppUser>("partner", u => u.Kind == "partner", o => o.Type.DisplayName = "Partners");
            extra?.Invoke(b);
        });
}
