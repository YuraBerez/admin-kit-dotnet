using AdminKit.Authorization;
using AdminKit.Security;
using Microsoft.Extensions.Logging;

namespace AdminKit.Tests.Authorization;

public sealed class AdminAuthorizationTests
{
    private readonly EvaluatorKit _kit = new();
    private readonly Guid _admin = Guid.NewGuid();
    private readonly AdminAuthenticationState _state = new();
    private readonly ListLogger<AdminAuthorization> _log = new();

    [Fact]
    public async Task Has_and_ensure_use_the_scope_principal()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);
        _state.Set(Principals.Admin(_admin));
        var authorization = Create(mfa: false);

        Assert.True(await authorization.HasPermissionAsync(EvaluatorKit.Read));
        Assert.False(await authorization.HasPermissionAsync(EvaluatorKit.Write));
        await authorization.EnsurePermissionAsync(EvaluatorKit.Read);
    }

    [Fact]
    public async Task Ensure_throws_with_the_reason_and_logs_a_warning()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Secret);
        _state.Set(Principals.Admin(_admin, mfa: true));

        // The MFA state comes from IAdminContext, not from the claims.
        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => Create(mfa: false).EnsurePermissionAsync(EvaluatorKit.Secret));

        Assert.Equal(EvaluatorKit.Secret, ex.Permission);
        Assert.Equal(AdminForbiddenReason.MfaRequired, ex.Reason);
        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(_admin.ToString(), entry.Message, StringComparison.Ordinal);
        await Create(mfa: true).EnsurePermissionAsync(EvaluatorKit.Secret);
    }

    [Fact]
    public async Task No_admin_in_the_scope_is_not_signed_in()
    {
        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => Create(mfa: true).EnsurePermissionAsync(EvaluatorKit.Read));

        Assert.Equal(AdminForbiddenReason.NotSignedIn, ex.Reason);
    }

    private AdminAuthorization Create(bool mfa) =>
        new(_state, new FixedContext(_state, mfa), _kit.Evaluator, _log);

    private sealed class FixedContext(AdminAuthenticationState state, bool mfa) : IAdminContext
    {
        public AdminActor Actor => new AdminContext(state).Actor;

        public bool IsMfaSession => mfa;

        public System.Net.IPAddress? RemoteIp => null;

        public string CorrelationId => "test";
    }
}
