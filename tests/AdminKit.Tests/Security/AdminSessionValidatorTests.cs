using System.Security.Claims;
using AdminKit.Security;

namespace AdminKit.Tests.Security;

public sealed class AdminSessionValidatorTests
{
    private readonly SessionFixture _fixture = new();
    private readonly Guid _id = Guid.NewGuid();

    public AdminSessionValidatorTests() => _fixture.Store.Set(_id);

    [Fact]
    public async Task A_fresh_session_is_checked_against_the_store_and_gets_a_check_time()
    {
        var check = await _fixture.Validator.ValidateAsync(_fixture.Admin(_id), null, CancellationToken.None);

        Assert.True(check.IsValid);
        Assert.Equal(_fixture.Time.GetUtcNow(), check.CheckedAt);
        Assert.Equal(1, _fixture.Store.Reads);
    }

    [Fact]
    public async Task Within_the_interval_the_store_is_not_read()
    {
        var lastCheck = _fixture.Time.GetUtcNow();
        _fixture.Time.Advance(TimeSpan.FromSeconds(59));

        var check = await _fixture.Validator.ValidateAsync(_fixture.Admin(_id), lastCheck, CancellationToken.None);

        Assert.True(check.IsValid);
        Assert.Null(check.CheckedAt);
        Assert.Equal(0, _fixture.Store.Reads);
    }

    [Fact]
    public async Task After_the_interval_a_changed_stamp_ends_the_session()
    {
        var user = _fixture.Admin(_id);
        var lastCheck = _fixture.Time.GetUtcNow();
        _fixture.Store.Set(_id, stamp: "stamp-2");

        Assert.True((await _fixture.Validator.ValidateAsync(user, lastCheck, CancellationToken.None)).IsValid);
        _fixture.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.False((await _fixture.Validator.ValidateAsync(user, lastCheck, CancellationToken.None)).IsValid);
    }

    [Fact]
    public async Task Interval_zero_checks_every_time()
    {
        _fixture.Options.Session.SecurityStampValidationInterval = TimeSpan.Zero;

        await _fixture.Validator.ValidateAsync(_fixture.Admin(_id), _fixture.Time.GetUtcNow(), CancellationToken.None);

        Assert.Equal(1, _fixture.Store.Reads);
    }

    [Fact]
    public async Task An_inactive_or_deleted_admin_ends_the_session()
    {
        _fixture.Store.Set(_id, active: false);
        Assert.False((await _fixture.Validator.ValidateAsync(_fixture.Admin(_id), null, CancellationToken.None)).IsValid);

        _fixture.Store.Remove(_id);
        Assert.False((await _fixture.Validator.ValidateAsync(_fixture.Admin(_id), null, CancellationToken.None)).IsValid);
    }

    [Fact]
    public async Task The_absolute_limit_counts_from_the_sign_in_time()
    {
        var user = _fixture.Admin(_id);
        _fixture.Time.Advance(TimeSpan.FromHours(8));
        Assert.True((await _fixture.Validator.ValidateAsync(user, null, CancellationToken.None)).IsValid);

        _fixture.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.False((await _fixture.Validator.ValidateAsync(user, _fixture.Time.GetUtcNow(), CancellationToken.None)).IsValid);
    }

    [Fact]
    public async Task A_sign_in_time_in_the_future_or_missing_is_rejected()
    {
        var future = _fixture.Admin(_id, authTime: _fixture.Time.GetUtcNow().AddHours(1));
        var missing = new ClaimsPrincipal(new ClaimsIdentity(
            _fixture.Admin(_id).Claims.Where(c => c.Type != AdminClaims.AuthTime), AdminKitAuthentication.Scheme));

        Assert.False((await _fixture.Validator.ValidateAsync(future, null, CancellationToken.None)).IsValid);
        Assert.False((await _fixture.Validator.ValidateAsync(missing, null, CancellationToken.None)).IsValid);
    }

    [Fact]
    public async Task Mfa_required_rejects_a_password_only_session()
    {
        var passwordOnly = _fixture.Admin(_id, mfa: false);
        Assert.False((await _fixture.Validator.ValidateAsync(passwordOnly, null, CancellationToken.None)).IsValid);

        _fixture.Options.Mfa = AdminMfaPolicy.SensitivePermissionsOnly;
        Assert.True((await _fixture.Validator.ValidateAsync(passwordOnly, null, CancellationToken.None)).IsValid);
    }

    [Fact]
    public async Task A_principal_without_an_admin_id_or_stamp_is_rejected_at_the_check()
    {
        var claims = _fixture.Admin(_id).Claims.Where(c => c.Type != AdminClaims.Stamp);
        var noStamp = new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme));

        Assert.False((await _fixture.Validator.ValidateAsync(noStamp, null, CancellationToken.None)).IsValid);
    }

    [Fact]
    public async Task An_ended_session_is_rejected_even_within_the_stamp_interval()
    {
        var user = _fixture.Admin(_id);
        var lastCheck = _fixture.Time.GetUtcNow();
        _fixture.Sessions.End();

        var check = await _fixture.Validator.ValidateAsync(user, lastCheck, CancellationToken.None);

        Assert.False(check.IsValid);
        Assert.Equal(0, _fixture.Store.Reads);
    }

    [Fact]
    public async Task A_valid_session_ID_paired_with_another_admins_ID_is_rejected()
    {
        var session = Guid.NewGuid();
        var owner = Guid.NewGuid();
        _fixture.Sessions.Bind(session, owner);
        _fixture.Store.Set(owner);
        _fixture.Store.Set(_id);

        Assert.True((await _fixture.Validator.ValidateAsync(_fixture.Admin(owner, sessionId: session), null, CancellationToken.None)).IsValid);
        Assert.False((await _fixture.Validator.ValidateAsync(_fixture.Admin(_id, sessionId: session), null, CancellationToken.None)).IsValid);
    }

    [Fact]
    public async Task The_session_is_looked_up_at_every_check()
    {
        var user = _fixture.Admin(_id);
        var lastCheck = _fixture.Time.GetUtcNow();

        await _fixture.Validator.ValidateAsync(user, lastCheck, CancellationToken.None);
        await _fixture.Validator.ValidateAsync(user, lastCheck, CancellationToken.None);

        Assert.Equal(2, _fixture.Sessions.Reads);
    }

    [Fact]
    public async Task A_cookie_without_a_session_id_is_rejected()
    {
        var identity = new ClaimsIdentity(_fixture.Admin(_id).Claims.Where(c => c.Type != AdminClaims.SessionId), AdminKitAuthentication.Scheme);

        var check = await _fixture.Validator.ValidateAsync(new ClaimsPrincipal(identity), null, CancellationToken.None);

        Assert.False(check.IsValid);
    }
}
