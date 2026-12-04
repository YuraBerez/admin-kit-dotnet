using AdminKit.Accounts;
using AdminKit.Auth;
using AdminKit.Security;

namespace AdminKit.Tests.Accounts;

public sealed class AccountRulesTests
{
    [Theory]
    [InlineData("", "Empty")]
    [InlineData("short pass", "TooShort")]
    [InlineData("ann@example.com", "SameAsAccount")]
    [InlineData("Ann Example Admin", "SameAsAccount")]
    [InlineData("unbelievable", "Common")]
    [InlineData("correct horse battery staple", null)]
    public void Check_gives_the_rule_that_a_password_breaks(string password, string? problem) =>
        Assert.Equal(problem, AdminPasswordPolicy.Check(password, 12, "ann@example.com", "Ann Example Admin")?.ToString());

    [Fact]
    public void A_password_over_the_maximum_is_too_long() =>
        Assert.Equal(AdminPasswordProblem.TooLong, AdminPasswordPolicy.Check(new string('x', AdminPasswordPolicy.MaxLength + 1), 12, null, null));

    [Theory]
    [InlineData(null, false)]
    [InlineData("   ", false)]
    [InlineData("Ann", true)]
    [InlineData("  Ann  ", true)]
    public void A_display_name_is_not_empty(string? name, bool valid) =>
        Assert.Equal(valid, AdminLinkService.IsValidDisplayName(name));

    [Fact]
    public void A_display_name_has_at_most_100_characters()
    {
        Assert.True(AdminLinkService.IsValidDisplayName(new string('a', 100)));
        Assert.False(AdminLinkService.IsValidDisplayName(new string('a', 101)));
    }

    [Theory]
    [InlineData("https://localhost/admin/access-denied?ReturnUrl=%2Fadmin%2Fadmins", "https://localhost/admin/step-up?ReturnUrl=%2Fadmin%2Fadmins")]
    [InlineData("/app/admin/access-denied", "/app/admin/step-up")]
    [InlineData("https://localhost/admin/other?x=1", "https://localhost/admin/other?x=1")]
    public void The_mfa_redirect_goes_to_the_step_up_page_with_the_same_query(string accessDenied, string expected) =>
        Assert.Equal(expected, AdminKitAuthentication.StepUpUri(accessDenied));

    [Theory]
    [InlineData(true, null, "Active")]
    [InlineData(true, -1, "Active")]
    [InlineData(true, 1, "Locked")]
    [InlineData(false, 1, "Deactivated")]
    public void The_status_of_an_account(bool active, int? lockoutMinutes, string status)
    {
        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(Enum.Parse<AdminAccountStatus>(status), AdminManagementService.StatusOf(active, lockoutMinutes is { } m ? now.AddMinutes(m) : null, now));
    }
}
