using AdminKit.Modules;
using AdminKit.TestModule;
using AdminKit.Tests.Authorization;
using AdminKit.Users;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Users;

public sealed class AdminUserValuesTests
{
    private static readonly AdminUserType Customer = AdminUserType.Create("customer", typeof(FakeUserStore), new AdminUserTypeOptions { DisplayName = "Customers" });
    private readonly ListLogger<AdminUserValues> _log = new();
    private readonly AdminUserValues _values;

    public AdminUserValuesTests()
    {
        var factory = new ResourceManagerStringLocalizerFactory(Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance);
        _values = new AdminUserValues(new AdminModuleStrings(AdminModuleCatalog.Build([], null), factory), new StringLocalizer<AdminKitStrings>(factory), _log);
    }

    [Theory]
    [InlineData("https://example.com/a?b=1", true)]
    [InlineData("http://example.com", true)]
    [InlineData("mailto:ada@example.com", true)]
    [InlineData("HTTPS://EXAMPLE.COM", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("JavaScript:alert(1)", false)]
    [InlineData("data:text/html,<b>x</b>", false)]
    [InlineData("vbscript:x", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("/relative/path", false)]
    [InlineData("example.com", false)]
    [InlineData("", false)]
    public void A_url_is_a_link_only_for_http_https_and_mailto(string value, bool link) =>
        Assert.Equal(link, AdminUserValues.SafeLink(value) is not null);

    [Fact]
    public void A_url_value_that_is_not_a_string_is_not_a_link() => Assert.Null(AdminUserValues.SafeLink(new Uri("https://example.com")));

    public static TheoryData<AdminUserFieldKind, object?, string> Formats => new()
    {
        { AdminUserFieldKind.Text, null, "—" },
        { AdminUserFieldKind.Text, "Ada", "Ada" },
        { AdminUserFieldKind.Url, "javascript:alert(1)", "javascript:alert(1)" },
        { AdminUserFieldKind.Boolean, true, "Yes" },
        { AdminUserFieldKind.Boolean, false, "No" },
        { AdminUserFieldKind.Date, new DateOnly(2026, 3, 4), "2026-03-04" },
        { AdminUserFieldKind.DateTime, new DateTimeOffset(2026, 3, 4, 5, 6, 0, TimeSpan.FromHours(2)), "2026-03-04 03:06 UTC" },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Values_show_by_kind(AdminUserFieldKind kind, object? value, string text) =>
        Assert.Equal(text, _values.Format(Customer, new AdminUserField { Key = "f", Label = "F", Kind = kind }, value));

    [Fact]
    public void A_choice_shows_its_label_and_an_unknown_choice_its_value()
    {
        var plan = FakeUserTypes.CustomerFields[0];

        Assert.Equal("Pro", _values.Format(Customer, plan, "pro"));
        Assert.Equal("gold", _values.Format(Customer, plan, "gold"));
    }

    [Fact]
    public void A_value_of_the_wrong_type_shows_as_text_with_one_warning_per_field_and_never_the_value()
    {
        var age = new AdminUserField { Key = "age", Label = "Age", Kind = AdminUserFieldKind.WholeNumber };

        Assert.Equal("42", _values.Format(Customer, age, 42));
        Assert.Equal("43", _values.Format(Customer, age, 43));

        var warning = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("'age'", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("42", warning.Message, StringComparison.Ordinal);
    }
}
