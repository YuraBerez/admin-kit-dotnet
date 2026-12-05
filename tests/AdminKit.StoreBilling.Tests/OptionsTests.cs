using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>The checks at the call (B1 to B4, docs/plans/subscriptions.md section 4).</summary>
public sealed class OptionsTests
{
    [Fact]
    public void MapUserType_uses_the_default_subject_type_of_the_SDK()
    {
        var settings = new AdminStoreBillingOptions().MapUserType("customer").Build();

        Assert.Equal(EntitlementSubject.DefaultType, settings.SubjectTypes["customer"]);
    }

    [Fact]
    public void MapUserType_keeps_a_custom_subject_type_per_user_type()
    {
        var settings = new AdminStoreBillingOptions().MapUserType("customer").MapUserType("partner", "partner_account").Build();

        Assert.Equal("user", settings.SubjectTypes["customer"]);
        Assert.Equal("partner_account", settings.SubjectTypes["partner"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Customer")]
    [InlineData("1customer")]
    [InlineData("cus-tomer")]
    [InlineData(" customer")]
    [InlineData("an_user_type_key_that_is_longer_than_forty")]
    public void B1_a_user_type_key_that_breaks_the_key_rule_is_refused(string key)
    {
        var ex = Assert.Throws<ArgumentException>(() => new AdminStoreBillingOptions().MapUserType(key));

        Assert.Equal("userType", ex.ParamName);
    }

    [Fact]
    public void B1_a_user_type_is_mapped_once()
    {
        var options = new AdminStoreBillingOptions().MapUserType("customer");

        var ex = Assert.Throws<ArgumentException>(() => options.MapUserType("customer", "other"));

        Assert.Contains("'customer' is already mapped", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" user")]
    [InlineData("user ")]
    public void B2_an_empty_or_padded_subject_type_is_refused(string subjectType)
    {
        var ex = Assert.Throws<ArgumentException>(() => new AdminStoreBillingOptions().MapUserType("customer", subjectType));

        Assert.Equal("subjectType", ex.ParamName);
    }

    [Fact]
    public void B2_a_subject_type_is_at_most_64_characters()
    {
        _ = new AdminStoreBillingOptions().MapUserType("customer", new string('s', 64));

        var ex = Assert.Throws<ArgumentException>(() => new AdminStoreBillingOptions().MapUserType("customer", new string('s', 65)));

        Assert.Equal("subjectType", ex.ParamName);
    }

    [Fact]
    public void B3_two_user_types_cannot_share_one_subject_type()
    {
        var options = new AdminStoreBillingOptions().MapUserType("customer");

        var ex = Assert.Throws<ArgumentException>(() => options.MapUserType("partner"));

        Assert.Contains("'customer' already uses the subject type 'user'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_arguments_are_refused()
    {
        Assert.Throws<ArgumentNullException>(() => new AdminStoreBillingOptions().MapUserType(null!));
        Assert.Throws<ArgumentNullException>(() => new AdminStoreBillingOptions().MapUserType("customer", null!));
    }

    [Fact]
    public void OperationTimeout_defaults_to_30_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), new AdminStoreBillingOptions().OperationTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), new AdminStoreBillingOptions().Build().OperationTimeout);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(300)]
    public void B4_OperationTimeout_accepts_1_second_to_5_minutes(int seconds)
    {
        var options = new AdminStoreBillingOptions { OperationTimeout = TimeSpan.FromSeconds(seconds) };

        Assert.Equal(TimeSpan.FromSeconds(seconds), options.Build().OperationTimeout);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    [InlineData(300_001)]
    [InlineData(-1_000)]
    public void B4_OperationTimeout_out_of_range_is_refused(int milliseconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdminStoreBillingOptions { OperationTimeout = TimeSpan.FromMilliseconds(milliseconds) });

    [Fact]
    public void Build_takes_a_snapshot()
    {
        var options = new AdminStoreBillingOptions().MapUserType("customer");
        var settings = options.Build();

        options.MapUserType("partner", "partner");
        options.OperationTimeout = TimeSpan.FromSeconds(5);

        Assert.Single(settings.SubjectTypes);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.OperationTimeout);
    }

    [Fact]
    public void MapUserType_refuses_a_ninth_user_type()
    {
        var options = new AdminStoreBillingOptions();
        for (var i = 0; i < 8; i++)
        {
            options.MapUserType($"type{i}", $"subject{i}");
        }

        var ex = Assert.Throws<ArgumentException>(() => options.MapUserType("type8", "subject8"));

        Assert.Contains("At most 8 user types", ex.Message, StringComparison.Ordinal);
        Assert.Equal(Enumerable.Range(0, 8).Select(i => $"type{i}"), options.Build().UserTypes);
    }
}
