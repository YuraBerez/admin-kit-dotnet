using AdminKit.Hosting;

namespace AdminKit.Tests.Hosting;

public sealed class AdminKitOptionsValidatorTests
{
    private const string Valid = "Host=localhost;Database=app;Username=app";
    private readonly AdminKitOptionsValidator _validator = new();

    [Fact]
    public void Valid_options_pass()
    {
        var options = new AdminKitOptions { MigrationsConnectionString = Valid, MigrationsGrantTo = "runtime", ApplyMigrationsOnStart = true, TotpIssuer = "Example Admin" }.UseNpgsql(Valid);

        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void UseNpgsql_not_called_fails_with_the_fix()
    {
        var result = _validator.Validate(null, new AdminKitOptions());

        Assert.True(result.Failed);
        Assert.Contains("UseNpgsql", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not a connection string")]
    [InlineData("Host=localhost;NoSuchKeyword=1")]
    public void Connection_string_that_does_not_parse_fails(string connectionString)
    {
        var result = _validator.Validate(null, new AdminKitOptions().UseNpgsql(connectionString));

        Assert.True(result.Failed);
        Assert.Contains("UseNpgsql", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(connectionString, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Migrations_connection_string_that_does_not_parse_fails()
    {
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsConnectionString = "nonsense" }.UseNpgsql(Valid));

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
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsConnectionString = Valid, MigrationsGrantTo = role }.UseNpgsql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.MigrationsGrantTo), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void MigrationsGrantTo_needs_a_migrations_connection_string()
    {
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsGrantTo = "runtime" }.UseNpgsql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.MigrationsConnectionString), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void MigrationsGrantTo_cannot_be_the_migration_user()
    {
        var options = new AdminKitOptions { MigrationsConnectionString = "Host=localhost;Username=owner", MigrationsGrantTo = "owner" }.UseNpgsql(Valid);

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
        Assert.ThrowsAny<ArgumentException>(() => new AdminKitOptions().UseNpgsql(connectionString!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void TotpIssuer_is_required(string? issuer)
    {
        var result = _validator.Validate(null, new AdminKitOptions { TotpIssuer = issuer }.UseNpgsql(Valid));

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

    private static AdminKitOptions Auth() => new AdminKitOptions { TotpIssuer = "Example Admin" }.UseNpgsql(Valid);
}
