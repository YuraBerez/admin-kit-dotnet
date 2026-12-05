using AdminKit.TestModule;
using AdminKit.Users;

namespace AdminKit.Tests.Users;

public sealed class AdminUserStartCheckTests
{
    [Theory]
    [InlineData("customer", true)]
    [InlineData("a", true)]
    [InlineData("b2b_user", true)]
    [InlineData("", false)]
    [InlineData("Customer", false)]
    [InlineData("2nd", false)]
    [InlineData("a-b", false)]
    [InlineData("a.b", false)]
    [InlineData("a b", false)]
    public void V20_the_key_rule(string key, bool valid) => Assert.Equal(valid, Errors(key).Count == 0);

    [Fact]
    public void V20_the_key_is_at_most_40_characters_and_unique()
    {
        Assert.Empty(Errors(new string('a', 40)));
        Assert.Single(Errors(new string('a', 41)));
        var catalog = AdminUserTypeCatalog.Build([Type("customer"), Type("customer")]);
        Assert.Contains("already registered", Assert.Single(catalog.Errors), StringComparison.Ordinal);
        Assert.Single(catalog.Types);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("role")]
    [InlineData("token")]
    [InlineData("invitation")]
    [InlineData("audit")]
    public void V21_a_key_cannot_be_a_built_in_audit_target_type(string key) =>
        Assert.Contains("reserved", Assert.Single(Errors(key)), StringComparison.Ordinal);

    [Fact]
    public void V22_the_display_name_is_required() =>
        Assert.Contains("DisplayName is empty", Assert.Single(Errors("customer", t => t.DisplayName = " ")), StringComparison.Ordinal);

    [Fact]
    public void V23_a_capability_flag_that_the_store_does_not_implement_fails()
    {
        var error = Assert.Single(AdminUserTypeCatalog.Build([AdminUserType.Create("partner", typeof(ReadOnlyUserStore), Options(t => t.Capabilities = AdminUserCapabilities.Block | AdminUserCapabilities.EditProfile))]).Errors);

        Assert.Contains("EditProfile, Block", error, StringComparison.Ordinal);
        Assert.Empty(Errors("customer", t => t.Capabilities = AdminUserCapabilities.None));
    }

    [Theory]
    [InlineData(0.5, false)]
    [InlineData(1, true)]
    [InlineData(300, true)]
    [InlineData(301, false)]
    public void V26_the_store_timeout_is_1_second_to_5_minutes(double seconds, bool valid) =>
        Assert.Equal(valid, Errors("customer", t => t.StoreTimeout = TimeSpan.FromSeconds(seconds)).Count == 0);

    public static TheoryData<AdminUserField, string> BadFields => new()
    {
        { new() { Key = "Plan", Label = "Plan", Kind = AdminUserFieldKind.Text }, "key is not valid" },
        { new() { Key = new string('a', 51), Label = "Long", Kind = AdminUserFieldKind.Text }, "key is not valid" },
        { new() { Key = "email", Label = "Email", Kind = AdminUserFieldKind.Text }, "reserved" },
        { new() { Key = "note", Label = " ", Kind = AdminUserFieldKind.Text }, "Label is empty" },
        { new() { Key = "note", Label = "Note", Kind = (AdminUserFieldKind)99 }, "not a field kind" },
        { new() { Key = "age", Label = "Age", Kind = AdminUserFieldKind.WholeNumber, Filterable = true }, "Filterable is only" },
        { new() { Key = "plan", Label = "Plan", Kind = AdminUserFieldKind.Choice }, "at least one choice" },
        { new() { Key = "plan", Label = "Plan", Kind = AdminUserFieldKind.Choice, Choices = [new("a", "A"), new("a", "B")] }, "not unique" },
        { new() { Key = "plan", Label = "Plan", Kind = AdminUserFieldKind.Choice, Choices = [new(string.Empty, "A")] }, "value and a label" },
        { new() { Key = "note", Label = "Note", Kind = AdminUserFieldKind.Text, Choices = [new("a", "A")] }, "only for the kind Choice" },
        { new() { Key = "note", Label = "Note", Kind = AdminUserFieldKind.Text, MaxLength = 0 }, "MaxLength is 0" },
        { new() { Key = "note", Label = "Note", Kind = AdminUserFieldKind.Text, MaxLength = 4001 }, "MaxLength is 4001" },
        { new() { Key = "age", Label = "Age", Kind = AdminUserFieldKind.WholeNumber, MaxLength = 10 }, "on a text kind only" },
        { new() { Key = "note", Label = "Note", Kind = AdminUserFieldKind.Text, Pattern = "([a-z" }, "Pattern does not compile" },
        { new() { Key = "age", Label = "Age", Kind = AdminUserFieldKind.WholeNumber, Pattern = "\\d+" }, "only for the text kinds" },
        { new() { Key = "age", Label = "Age", Kind = AdminUserFieldKind.WholeNumber, Min = 1 }, "Min is a Int32" },
        { new() { Key = "age", Label = "Age", Kind = AdminUserFieldKind.WholeNumber, Min = 10L, Max = 1L }, "Min is greater than Max" },
        { new() { Key = "born", Label = "Born", Kind = AdminUserFieldKind.Date, Max = DateTime.UnixEpoch }, "needs a DateOnly" },
        { new() { Key = "note", Label = "Note", Kind = AdminUserFieldKind.Text, Min = 1L }, "Min and Max are only" },
    };

    [Theory]
    [MemberData(nameof(BadFields))]
    public void V24_V25_a_field_that_breaks_a_rule_fails(AdminUserField field, string error) =>
        Assert.Contains(Errors("customer", t => t.Fields.Add(field)), e => e.Contains(error, StringComparison.Ordinal) && e.StartsWith("User type 'customer'", StringComparison.Ordinal));

    [Fact]
    public void V24_a_duplicate_field_key_and_a_null_field_fail()
    {
        var errors = Errors("customer", t =>
        {
            t.Fields.Add(new() { Key = "note", Label = "Note", Kind = AdminUserFieldKind.Text });
            t.Fields.Add(new() { Key = "note", Label = "Note 2", Kind = AdminUserFieldKind.Text });
            t.Fields.Add(null!);
        });

        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Valid_fields_of_every_kind_pass()
    {
        Assert.Empty(Errors("customer", t =>
        {
            foreach (var field in FakeUserTypes.CustomerFields)
            {
                t.Fields.Add(field);
            }

            t.Fields.Add(new() { Key = "age", Label = "Age", Kind = AdminUserFieldKind.WholeNumber, Min = 0L, Max = 150L });
            t.Fields.Add(new() { Key = "rating", Label = "Rating", Kind = AdminUserFieldKind.DecimalNumber, Min = 0m });
            t.Fields.Add(new() { Key = "born", Label = "Born", Kind = AdminUserFieldKind.Date, Max = new DateOnly(2026, 1, 1) });
            t.Fields.Add(new() { Key = "seen", Label = "Seen", Kind = AdminUserFieldKind.DateTime });
            t.Fields.Add(new() { Key = "bio", Label = "Bio", Kind = AdminUserFieldKind.MultilineText, MaxLength = 4000 });
            t.Fields.Add(new() { Key = "phone", Label = "Phone", Kind = AdminUserFieldKind.Phone, Pattern = "^\\+?[0-9 ]+$" });
        }));
    }

    [Fact]
    public void Several_problems_of_several_types_are_all_reported()
    {
        var catalog = AdminUserTypeCatalog.Build(
        [
            Type("admin"),
            Type("customer", t => t.StoreTimeout = TimeSpan.Zero),
            Type("partner", t => t.Fields.Add(new() { Key = "id", Label = " ", Kind = AdminUserFieldKind.Text })),
        ]);

        Assert.Equal(4, catalog.Errors.Count);
    }

    private static AdminUserTypeOptions Options(Action<AdminUserTypeOptions>? configure = null)
    {
        var options = new AdminUserTypeOptions { DisplayName = "Users" };
        configure?.Invoke(options);
        return options;
    }

    private static AdminUserType Type(string key, Action<AdminUserTypeOptions>? configure = null) =>
        AdminUserType.Create(key, typeof(FakeUserStore), Options(configure));

    private static IReadOnlyList<string> Errors(string key, Action<AdminUserTypeOptions>? configure = null) =>
        AdminUserTypeCatalog.Build([Type(key, configure)]).Errors;
}
