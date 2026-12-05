using AdminKit.TestModule;
using AdminKit.Users;

namespace AdminKit.Tests.Users;

public sealed class AdminUserQueriesTests
{
    private static readonly AdminUserType Customer = AdminUserType.Create("customer", typeof(FakeUserStore), Options());

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("  ada  ", "ada")]
    public void The_search_text_is_trimmed_and_empty_is_none(string? text, string? expected) => Assert.Equal(expected, AdminUserQueries.Search(text));

    [Fact]
    public void A_long_search_text_is_cut_to_200_characters() =>
        Assert.Equal(200, AdminUserQueries.Search(new string('a', 300))!.Length);

    [Fact]
    public void A_valid_query_passes()
    {
        AdminUserQueries.Check(Customer, new AdminUserQuery());
        AdminUserQueries.Check(Customer, new AdminUserQuery
        {
            Search = "ada",
            Filters = new Dictionary<string, object> { ["plan"] = "pro", ["verified"] = false, ["note"] = "vip" },
            SortBy = "created_at",
            PageIndex = 3,
            PageSize = 100,
        });
        AdminUserQueries.Check(Customer, new AdminUserQuery { SortBy = "plan" });
    }

    public static TheoryData<AdminUserQuery> BadQueries => new()
    {
        new AdminUserQuery { Search = string.Empty },
        new AdminUserQuery { Search = " ada" },
        new AdminUserQuery { Search = new string('a', 201) },
        new AdminUserQuery { PageIndex = -1 },
        new AdminUserQuery { PageSize = 0 },
        new AdminUserQuery { PageSize = 101 },
        new AdminUserQuery { SortBy = "verified" },
        new AdminUserQuery { SortBy = "id" },
        new AdminUserQuery { Filters = new Dictionary<string, object> { ["website"] = "x" } },
        new AdminUserQuery { Filters = new Dictionary<string, object> { ["unknown"] = "x" } },
        new AdminUserQuery { Filters = new Dictionary<string, object> { ["plan"] = "gold" } },
        new AdminUserQuery { Filters = new Dictionary<string, object> { ["verified"] = "true" } },
        new AdminUserQuery { Filters = new Dictionary<string, object> { ["note"] = string.Empty } },
        new AdminUserQuery { Filters = new Dictionary<string, object> { ["note"] = 5 } },
        new AdminUserQuery { Filters = null! },
    };

    [Theory]
    [MemberData(nameof(BadQueries))]
    public void A_query_that_breaks_a_rule_is_refused(AdminUserQuery query) =>
        Assert.Throws<ArgumentException>(() => AdminUserQueries.Check(Customer, query));

    [Fact]
    public void The_error_names_the_key_and_never_the_value()
    {
        var ex = Assert.Throws<ArgumentException>(() => AdminUserQueries.Check(Customer, new AdminUserQuery { Filters = new Dictionary<string, object> { ["plan"] = "secret@example.com" } }));

        Assert.Contains("'plan'", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret@example.com", ex.Message, StringComparison.Ordinal);
    }

    private static AdminUserTypeOptions Options()
    {
        var options = new AdminUserTypeOptions { DisplayName = "Customers" };
        foreach (var field in FakeUserTypes.CustomerFields)
        {
            options.Fields.Add(field);
        }

        return options;
    }
}
