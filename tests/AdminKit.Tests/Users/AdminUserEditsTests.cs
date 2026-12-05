using AdminKit.Users;

namespace AdminKit.Tests.Users;

public sealed class AdminUserEditsTests
{
    private static AdminUserField Field(AdminUserFieldKind kind, bool required = false, int? maxLength = null, string? pattern = null, object? min = null, object? max = null, bool editable = true) => new()
    {
        Key = "f",
        Label = "F",
        Kind = kind,
        Editable = editable,
        Required = required,
        MaxLength = maxLength,
        Pattern = pattern,
        Min = min,
        Max = max,
        Choices = kind == AdminUserFieldKind.Choice ? [new("a", "A"), new("b", "B")] : [],
    };

    [Fact]
    public void A_field_that_is_not_editable_refuses_every_value()
    {
        Assert.Equal(AdminUserEdits.FieldNotEditable, AdminUserEdits.Check(Field(AdminUserFieldKind.Text, editable: false), "x"));
        Assert.Equal(AdminUserEdits.FieldNotEditable, AdminUserEdits.Check(Field(AdminUserFieldKind.Text, editable: false), null));
    }

    [Fact]
    public void Null_is_valid_only_for_an_optional_field_and_blank_text_is_never_sent()
    {
        Assert.Null(AdminUserEdits.Check(Field(AdminUserFieldKind.Text), null));
        Assert.Equal(AdminUserEdits.FieldRequired, AdminUserEdits.Check(Field(AdminUserFieldKind.Text, required: true), null));
        Assert.Equal(AdminUserEdits.FieldRequired, AdminUserEdits.Check(Field(AdminUserFieldKind.Text, required: true), "  "));
        Assert.Equal(AdminUserEdits.FieldInvalid, AdminUserEdits.Check(Field(AdminUserFieldKind.Text), "  "));
    }

    [Fact]
    public void Text_length_uses_MaxLength_or_200()
    {
        Assert.Null(AdminUserEdits.Check(Field(AdminUserFieldKind.Text), new string('x', 200)));
        Assert.Equal(AdminUserEdits.FieldTooLong, AdminUserEdits.Check(Field(AdminUserFieldKind.Text), new string('x', 201)));
        Assert.Null(AdminUserEdits.Check(Field(AdminUserFieldKind.MultilineText, maxLength: 5), "12345"));
        Assert.Equal(AdminUserEdits.FieldTooLong, AdminUserEdits.Check(Field(AdminUserFieldKind.MultilineText, maxLength: 5), "123456"));
    }

    [Fact]
    public void The_pattern_is_checked_and_a_slow_match_is_refused_by_its_timeout()
    {
        var digits = Field(AdminUserFieldKind.Phone, pattern: "^[0-9+ ]+$");
        Assert.Null(AdminUserEdits.Check(digits, "+1 555"));
        Assert.Equal(AdminUserEdits.FieldPattern, AdminUserEdits.Check(digits, "call me"));

        // Catastrophic backtracking: the 100 ms timeout stops it, and the value is refused.
        var slow = Field(AdminUserFieldKind.Text, maxLength: 4000, pattern: "^(a+)+$");
        Assert.Equal(AdminUserEdits.FieldPattern, AdminUserEdits.Check(slow, new string('a', 3990) + "!"));
    }

    [Theory]
    [InlineData("https://example.com/a", null)]
    [InlineData("http://example.com", null)]
    [InlineData("mailto:user@example.com", null)]
    [InlineData("javascript:alert(1)", AdminUserEdits.FieldUrl)]
    [InlineData("data:text/html,x", AdminUserEdits.FieldUrl)]
    [InlineData("/relative", AdminUserEdits.FieldUrl)]
    public void A_url_value_must_be_a_link_that_the_page_would_render(string value, string? expected) =>
        Assert.Equal(expected, AdminUserEdits.Check(Field(AdminUserFieldKind.Url), value));

    [Fact]
    public void Ranges_and_value_types_follow_the_kind()
    {
        var number = Field(AdminUserFieldKind.WholeNumber, min: 0L, max: 10L);
        Assert.Null(AdminUserEdits.Check(number, 0L));
        Assert.Null(AdminUserEdits.Check(number, 10L));
        Assert.Equal(AdminUserEdits.FieldRange, AdminUserEdits.Check(number, 11L));
        Assert.Equal(AdminUserEdits.FieldRange, AdminUserEdits.Check(number, -1L));
        Assert.Equal(AdminUserEdits.FieldInvalid, AdminUserEdits.Check(number, 5));

        var date = Field(AdminUserFieldKind.Date, min: new DateOnly(2000, 1, 1));
        Assert.Equal(AdminUserEdits.FieldRange, AdminUserEdits.Check(date, new DateOnly(1999, 12, 31)));
        Assert.Null(AdminUserEdits.Check(Field(AdminUserFieldKind.DecimalNumber, max: 1.5m), 1.5m));
        Assert.Null(AdminUserEdits.Check(Field(AdminUserFieldKind.DateTime), DateTimeOffset.UnixEpoch));
        Assert.Equal(AdminUserEdits.FieldInvalid, AdminUserEdits.Check(Field(AdminUserFieldKind.Boolean), "true"));
        Assert.Null(AdminUserEdits.Check(Field(AdminUserFieldKind.Boolean), false));
    }

    [Fact]
    public void A_choice_must_be_one_of_the_values()
    {
        Assert.Null(AdminUserEdits.Check(Field(AdminUserFieldKind.Choice), "a"));
        Assert.Equal(AdminUserEdits.FieldChoice, AdminUserEdits.Check(Field(AdminUserFieldKind.Choice), "A"));
        Assert.Equal(AdminUserEdits.FieldChoice, AdminUserEdits.Check(Field(AdminUserFieldKind.Choice), 1L));
    }

    [Theory]
    [InlineData(AdminUserFieldKind.WholeNumber, " -12 ", -12L)]
    [InlineData(AdminUserFieldKind.Boolean, "true", true)]
    [InlineData(AdminUserFieldKind.Text, "  ada  ", "ada")]
    [InlineData(AdminUserFieldKind.MultilineText, " a\nb ", " a\nb ")]
    public void The_form_text_parses_to_the_value_type_of_the_kind(AdminUserFieldKind kind, string text, object expected)
    {
        Assert.True(AdminUserEdits.TryParse(Field(kind), text, out var value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Dates_times_and_decimals_round_trip_through_the_form_text_and_bad_text_does_not_parse()
    {
        var time = new DateTimeOffset(2026, 3, 4, 5, 6, 0, TimeSpan.FromHours(2));
        Assert.Equal("2026-03-04T03:06", AdminUserEdits.ToText(Field(AdminUserFieldKind.DateTime), time));
        Assert.True(AdminUserEdits.TryParse(Field(AdminUserFieldKind.DateTime), "2026-03-04T03:06", out var parsed));
        Assert.Equal(time, parsed);
        Assert.True(AdminUserEdits.TryParse(Field(AdminUserFieldKind.Date), AdminUserEdits.ToText(Field(AdminUserFieldKind.Date), new DateOnly(2026, 1, 2)), out var date));
        Assert.Equal(new DateOnly(2026, 1, 2), date);
        Assert.True(AdminUserEdits.TryParse(Field(AdminUserFieldKind.DecimalNumber), AdminUserEdits.ToText(Field(AdminUserFieldKind.DecimalNumber), 1.25m), out var number));
        Assert.Equal(1.25m, number);
        Assert.True(AdminUserEdits.TryParse(Field(AdminUserFieldKind.Text), "   ", out var blank));
        Assert.Null(blank);
        Assert.Equal(string.Empty, AdminUserEdits.ToText(Field(AdminUserFieldKind.Text), null));

        Assert.False(AdminUserEdits.TryParse(Field(AdminUserFieldKind.WholeNumber), "1.5", out _));
        Assert.False(AdminUserEdits.TryParse(Field(AdminUserFieldKind.Date), "04.03.2026", out _));
        Assert.False(AdminUserEdits.TryParse(Field(AdminUserFieldKind.Boolean), "yes", out _));
        Assert.False(AdminUserEdits.TryParse(Field(AdminUserFieldKind.DecimalNumber), "1,5", out _));
    }

    [Theory]
    [InlineData("new@example.com", null)]
    [InlineData("ADA@example.com", AdminUserEdits.EmailSame)]
    [InlineData(" new@example.com", AdminUserEdits.EmailInvalid)]
    [InlineData("new@example", AdminUserEdits.EmailInvalid)]
    [InlineData("new@example.", AdminUserEdits.EmailInvalid)]
    [InlineData("a@b@example.com", AdminUserEdits.EmailInvalid)]
    [InlineData("@example.com", AdminUserEdits.EmailInvalid)]
    [InlineData("Ada <ada2@example.com>", AdminUserEdits.EmailInvalid)]
    [InlineData("", AdminUserEdits.EmailInvalid)]
    [InlineData(null, AdminUserEdits.EmailInvalid)]
    public void The_new_email_is_one_address_with_a_dot_in_the_domain_and_not_the_current_one(string? email, string? expected) =>
        Assert.Equal(expected, AdminUserEdits.CheckEmail(email, "ada@example.com"));

    [Fact]
    public void An_email_longer_than_254_characters_is_refused() =>
        Assert.Equal(AdminUserEdits.EmailInvalid, AdminUserEdits.CheckEmail(new string('a', 243) + "@example.com", null));

    [Fact]
    public void The_reason_is_trimmed_required_when_asked_and_at_most_1000_characters()
    {
        Assert.Equal(AdminUserEdits.ReasonRequired, AdminUserEdits.CheckReason("  ", required: true, out var none));
        Assert.Null(none);
        Assert.Null(AdminUserEdits.CheckReason(null, required: false, out _));
        Assert.Null(AdminUserEdits.CheckReason("  ticket 42 ", required: true, out var trimmed));
        Assert.Equal("ticket 42", trimmed);
        Assert.Equal(AdminUserEdits.ReasonTooLong, AdminUserEdits.CheckReason(new string('r', 1001), required: false, out _));
    }
}
