using AdminKit.Auth;

namespace AdminKit.Tests.Auth;

public sealed class AdminPasswordPolicyTests
{
    private const string Email = "owner@example.com";
    private const string Name = "Owner Name";

    [Theory]
    [InlineData(11, 12, false)]
    [InlineData(12, 12, true)]
    [InlineData(128, 12, true)]
    [InlineData(129, 12, false)]
    [InlineData(7, 8, false)]
    [InlineData(8, 8, true)]
    public void Length_rule(int length, int minLength, bool allowed)
    {
        var password = string.Concat(Enumerable.Repeat("q7Lx", 40))[..length];

        Assert.Equal(allowed, AdminPasswordPolicy.Validate(password, minLength, Email, Name) is null);
    }

    [Fact]
    public void Default_minimum_is_12()
    {
        Assert.Equal(12, new AdminPasswordOptions().MinLength);
        Assert.NotNull(AdminPasswordPolicy.Validate("q7Lxq7Lxq7L", new AdminPasswordOptions().MinLength, Email, Name));
    }

    [Theory]
    [InlineData("OWNER@EXAMPLE.COM")]
    [InlineData(" owner@example.com ")]
    [InlineData("owner name")]
    public void Email_and_display_name_are_refused_in_any_case(string password)
    {
        Assert.Contains("email or the display name", AdminPasswordPolicy.Validate(password, 8, Email, Name), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("PASSWORD")]
    [InlineData("12345678")]
    [InlineData("baseball")]
    public void Common_passwords_are_refused(string password)
    {
        Assert.Contains("too common", AdminPasswordPolicy.Validate(password, 8, Email, Name), StringComparison.Ordinal);
    }

    [Fact]
    public void No_composition_rules()
    {
        Assert.Null(AdminPasswordPolicy.Validate("correct horse battery staple", 12, Email, Name));
    }

    [Fact]
    public void Length_counts_text_elements_after_NFC()
    {
        // "e" + combining acute accent (2 chars) is one text element; a family emoji is one too.
        var decomposed = string.Concat(Enumerable.Repeat("é", 12));
        var family = string.Concat(Enumerable.Repeat("\U0001F468‍\U0001F469‍\U0001F467", 12));

        Assert.Null(AdminPasswordPolicy.Validate(decomposed, 12, Email, Name));
        Assert.NotNull(AdminPasswordPolicy.Validate(decomposed[..^2], 12, Email, Name));
        Assert.Null(AdminPasswordPolicy.Validate(family, 12, Email, Name));
        Assert.NotNull(AdminPasswordPolicy.Validate(string.Concat(Enumerable.Repeat("\U0001F468‍\U0001F469‍\U0001F467", 129)), 12, Email, Name));
    }

    [Fact]
    public void Empty_password_is_refused()
    {
        Assert.NotNull(AdminPasswordPolicy.Validate(string.Empty, 8, Email, Name));
        Assert.NotNull(AdminPasswordPolicy.Validate(null, 8, Email, Name));
    }
}
