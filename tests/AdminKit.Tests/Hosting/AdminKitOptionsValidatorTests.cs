using AdminKit.Hosting;

namespace AdminKit.Tests.Hosting;

public sealed class AdminKitOptionsValidatorTests
{
    private const string Valid = "Host=localhost;Database=app;Username=app";
    private readonly AdminKitOptionsValidator _validator = new();

    [Fact]
    public void Valid_options_pass()
    {
        var options = new AdminKitOptions { MigrationsConnectionString = Valid, MigrationsGrantTo = "runtime", ApplyMigrationsOnStart = true, TotpIssuer = "Example Admin" }.UsePostgreSql(Valid);

        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void UseNpgsql_not_called_fails_with_the_fix()
    {
        var result = _validator.Validate(null, new AdminKitOptions());

        Assert.True(result.Failed);
        Assert.Contains("UsePostgreSql", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not a connection string")]
    [InlineData("Host=localhost;NoSuchKeyword=1")]
    public void Connection_string_that_does_not_parse_fails(string connectionString)
    {
        var result = _validator.Validate(null, new AdminKitOptions().UsePostgreSql(connectionString));

        Assert.True(result.Failed);
        Assert.Contains("UsePostgreSql", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(connectionString, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Migrations_connection_string_that_does_not_parse_fails()
    {
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsConnectionString = "nonsense" }.UsePostgreSql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.MigrationsConnectionString), result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public")]
    [InlineData("PUBLIC")]
    [InlineData("pg_read_all_data")]
    [InlineData("")]
    public void MigrationsGrantTo_rejects_names_that_are_not_allowed(string role)
    {
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsConnectionString = Valid, MigrationsGrantTo = role }.UsePostgreSql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.MigrationsGrantTo), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void MigrationsGrantTo_needs_a_migrations_connection_string()
    {
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsGrantTo = "runtime" }.UsePostgreSql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.MigrationsConnectionString), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void MigrationsGrantTo_cannot_be_the_migration_user()
    {
        var options = new AdminKitOptions { MigrationsConnectionString = "Host=localhost;Username=owner", MigrationsGrantTo = "owner" }.UsePostgreSql(Valid);

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("user of MigrationsConnectionString", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void UseNpgsql_needs_a_value(string? connectionString)
    {
        Assert.ThrowsAny<ArgumentException>(() => new AdminKitOptions().UsePostgreSql(connectionString!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void TotpIssuer_is_required(string? issuer)
    {
        var result = _validator.Validate(null, new AdminKitOptions { TotpIssuer = issuer }.UsePostgreSql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.TotpIssuer), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Defaults_are_valid()
    {
        var options = Auth();

        Assert.True(_validator.Validate(null, options).Succeeded);
        Assert.Equal(AdminMfaPolicy.Required, options.Mfa);
        Assert.Equal(TimeSpan.FromMinutes(30), options.Session.IdleTimeout);
        Assert.Equal(TimeSpan.FromHours(8), options.Session.AbsoluteTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), options.Session.SecurityStampValidationInterval);
        Assert.Equal(5, options.SignIn.MaxFailedAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), options.SignIn.LockoutDuration);
        Assert.Equal(10, options.SignIn.RateLimitPerMinute);
        Assert.Equal(12, options.Password.MinLength);
        Assert.Equal(TimeSpan.FromHours(72), options.Invitations.Lifetime);
        Assert.Equal(TimeSpan.FromHours(24), options.Invitations.PasswordResetLifetime);
        Assert.False(options.AllowUnpersistedDataProtectionKeys);
    }

    public static TheoryData<string, Action<AdminKitOptions>> OutOfRange => new()
    {
        { "Mfa", o => o.Mfa = (AdminMfaPolicy)7 },
        { "Session.IdleTimeout", o => o.Session.IdleTimeout = TimeSpan.FromMinutes(4) },
        { "Session.IdleTimeout", o => { o.Session.IdleTimeout = TimeSpan.FromHours(13); o.Session.AbsoluteTimeout = TimeSpan.FromDays(1); } },
        { "Session.AbsoluteTimeout", o => o.Session.AbsoluteTimeout = TimeSpan.FromMinutes(29) },
        { "Session.AbsoluteTimeout", o => o.Session.AbsoluteTimeout = TimeSpan.FromDays(8) },
        { "Session.SecurityStampValidationInterval", o => o.Session.SecurityStampValidationInterval = TimeSpan.FromSeconds(-1) },
        { "Session.SecurityStampValidationInterval", o => o.Session.SecurityStampValidationInterval = TimeSpan.FromMinutes(31) },
        { "SignIn.MaxFailedAttempts", o => o.SignIn.MaxFailedAttempts = 2 },
        { "SignIn.MaxFailedAttempts", o => o.SignIn.MaxFailedAttempts = 21 },
        { "SignIn.LockoutDuration", o => o.SignIn.LockoutDuration = TimeSpan.FromSeconds(59) },
        { "SignIn.LockoutDuration", o => o.SignIn.LockoutDuration = TimeSpan.FromHours(25) },
        { "SignIn.RateLimitPerMinute", o => o.SignIn.RateLimitPerMinute = 2 },
        { "SignIn.RateLimitPerMinute", o => o.SignIn.RateLimitPerMinute = 101 },
        { "Password.MinLength", o => o.Password.MinLength = 7 },
        { "Password.MinLength", o => o.Password.MinLength = 65 },
        { "Invitations.Lifetime", o => o.Invitations.Lifetime = TimeSpan.FromMinutes(59) },
        { "Invitations.Lifetime", o => o.Invitations.Lifetime = TimeSpan.FromDays(15) },
        { "Invitations.PasswordResetLifetime", o => o.Invitations.PasswordResetLifetime = TimeSpan.FromMinutes(14) },
        { "Invitations.PasswordResetLifetime", o => o.Invitations.PasswordResetLifetime = TimeSpan.FromDays(8) },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void Values_out_of_range_fail_with_the_option_name(string name, Action<AdminKitOptions> change)
    {
        var options = Auth();
        change(options);

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(name, result.FailureMessage, StringComparison.Ordinal);
    }

    public static TheoryData<Action<AdminKitOptions>> Limits => new()
    {
        o => { o.Session.IdleTimeout = TimeSpan.FromMinutes(5); o.Session.AbsoluteTimeout = TimeSpan.FromMinutes(5); },
        o => { o.Session.IdleTimeout = TimeSpan.FromHours(12); o.Session.AbsoluteTimeout = TimeSpan.FromDays(7); },
        o => o.Session.SecurityStampValidationInterval = TimeSpan.Zero,
        o => o.Session.SecurityStampValidationInterval = TimeSpan.FromMinutes(30),
        o => { o.SignIn.MaxFailedAttempts = 3; o.SignIn.LockoutDuration = TimeSpan.FromMinutes(1); o.SignIn.RateLimitPerMinute = 3; },
        o => { o.SignIn.MaxFailedAttempts = 20; o.SignIn.LockoutDuration = TimeSpan.FromHours(24); o.SignIn.RateLimitPerMinute = 100; },
        o => o.Password.MinLength = 8,
        o => o.Password.MinLength = 64,
        o => { o.Invitations.Lifetime = TimeSpan.FromHours(1); o.Invitations.PasswordResetLifetime = TimeSpan.FromMinutes(15); },
        o => { o.Invitations.Lifetime = TimeSpan.FromDays(14); o.Invitations.PasswordResetLifetime = TimeSpan.FromDays(7); },
        o => o.Mfa = AdminMfaPolicy.SensitivePermissionsOnly,
    };

    [Theory]
    [MemberData(nameof(Limits))]
    public void Values_at_the_limits_pass(Action<AdminKitOptions> change)
    {
        var options = Auth();
        change(options);

        Assert.True(_validator.Validate(null, options).Succeeded, _validator.Validate(null, options).FailureMessage);
    }

    [Theory]
    [InlineData("10.0.0.0")]
    [InlineData("10.0.0.0/33")]
    [InlineData("10.0.0.1/8")]
    [InlineData("not-a-network")]
    [InlineData("")]
    public void A_network_that_is_not_valid_fails(string cidr)
    {
        var result = _validator.Validate(null, Auth().AllowNetworks(cidr));

        Assert.True(result.Failed);
        Assert.Contains("AllowNetworks", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("https://admin.example.com")]
    [InlineData("admin.example.com/admin")]
    [InlineData("admin.example.com:port")]
    [InlineData("*")]
    [InlineData("admin.*.com")]
    public void A_host_that_is_not_valid_fails(string host)
    {
        var result = _validator.Validate(null, Auth().RequireHost(host));

        Assert.True(result.Failed);
        Assert.Contains("RequireHost", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_hosts_and_networks_pass()
    {
        var options = Auth()
            .RequireHost("admin.example.com", "*.example.com", "admin.example.com:8443", "admin.example.com:*", "10.0.0.5", "[2001:db8::1]:443")
            .AllowNetworks("10.0.0.0/8", "192.0.2.10/32", "2001:db8::/32");

        Assert.True(_validator.Validate(null, options).Succeeded, _validator.Validate(null, options).FailureMessage);
    }

    [Fact]
    public void Empty_or_null_arguments_throw_at_the_call()
    {
        Assert.Throws<ArgumentException>(() => Auth().RequireHost());
        Assert.Throws<ArgumentException>(() => Auth().AllowNetworks());
        Assert.Throws<ArgumentNullException>(() => Auth().RequireHost(null!));
        Assert.Throws<ArgumentNullException>(() => Auth().AllowNetworks(null!));
    }

    [Fact]
    public void Hsts_is_on_by_default() => Assert.True(new AdminKitOptions().Hsts);

    [Theory]
    [InlineData(null)]
    [InlineData(90)]
    [InlineData(3650)]
    public void Audit_RetentionDays_accepts_null_and_90_to_3650(int? days)
    {
        var options = Auth();
        options.Audit.RetentionDays = days;

        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(89)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3651)]
    public void Audit_RetentionDays_outside_90_to_3650_fails(int days)
    {
        var options = Auth();
        options.Audit.RetentionDays = days;

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Audit.RetentionDays", result.FailureMessage, StringComparison.Ordinal);
    }

    private static AdminKitOptions Auth() => new AdminKitOptions { TotpIssuer = "Example Admin" }.UsePostgreSql(Valid);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_product_name_fails(string name)
    {
        var result = _validator.Validate(null, new AdminKitOptions { TotpIssuer = "Example Admin", ProductName = name }.UsePostgreSql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.ProductName), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void A_product_name_over_100_characters_fails()
    {
        var result = _validator.Validate(null, new AdminKitOptions { TotpIssuer = "Example Admin", ProductName = new string('a', 101) }.UsePostgreSql(Valid));

        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData("/brand/logo.svg")]
    [InlineData("/logo.png?v=2")]
    [InlineData("data:image/svg+xml;base64,PHN2Zy8+")]
    public void A_logo_on_the_own_origin_or_a_data_image_passes(string url)
    {
        var options = new AdminKitOptions { TotpIssuer = "Example Admin", ProductName = "Acme Admin", LogoUrl = url }.UsePostgreSql(Valid);

        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("https://cdn.example.com/logo.svg")]
    [InlineData("//cdn.example.com/logo.svg")]
    [InlineData("/\\cdn.example.com/logo.svg")]
    [InlineData("logo.svg")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,x")]
    [InlineData("/")]
    [InlineData("/logo .svg")]
    public void A_logo_that_the_csp_blocks_fails(string url)
    {
        var result = _validator.Validate(null, new AdminKitOptions { TotpIssuer = "Example Admin", LogoUrl = url }.UsePostgreSql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.LogoUrl), result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#0F766E")]
    [InlineData("#abcdef")]
    public void A_primary_color_in_hex_passes(string color)
    {
        var options = new AdminKitOptions { TotpIssuer = "Example Admin", PrimaryColor = color }.UsePostgreSql(Valid);

        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("0F766E")]
    [InlineData("#FFF")]
    [InlineData("#0F766E80")]
    [InlineData("#GGGGGG")]
    [InlineData("red")]
    [InlineData("#0F766E;}body{x:y")]
    [InlineData("")]
    public void A_primary_color_that_is_not_hex_fails(string color)
    {
        var result = _validator.Validate(null, new AdminKitOptions { TotpIssuer = "Example Admin", PrimaryColor = color }.UsePostgreSql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.PrimaryColor), result.FailureMessage, StringComparison.Ordinal);
    }
}
