using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Shell;

namespace AdminKit.Tests.Authorization;

public sealed class AdminPermissionEvaluatorTests
{
    private readonly EvaluatorKit _kit = new();
    private readonly Guid _admin = Guid.NewGuid();

    [Fact]
    public async Task An_anonymous_user_is_not_signed_in() =>
        Assert.Equal(AdminForbiddenReason.NotSignedIn, await _kit.CheckAsync(Principals.Anonymous(), EvaluatorKit.Read));

    [Fact]
    public async Task A_host_principal_with_the_same_ID_is_not_an_admin()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);

        Assert.Equal(AdminForbiddenReason.NotSignedIn, await _kit.CheckAsync(Principals.Host(_admin), EvaluatorKit.Read));
        Assert.Equal(0, _kit.Store.Reads);
    }

    [Fact]
    public async Task A_permission_that_is_not_registered_is_denied_without_a_read()
    {
        _kit.Store.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin);

        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin(_admin, mfa: true), "test.unknown"));
        Assert.Equal(0, _kit.Store.Reads);
    }

    [Fact]
    public async Task An_admin_without_roles_is_denied() =>
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read));

    [Fact]
    public async Task An_admin_ID_that_is_not_a_guid_has_no_permissions()
    {
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin("admin-1"), EvaluatorKit.Read));
        Assert.Equal(0, _kit.Store.Reads);
    }

    [Fact]
    public async Task The_set_is_the_union_of_the_roles()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read).Custom(_admin, EvaluatorKit.Write);

        Assert.Null(await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read));
        Assert.Null(await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Write));
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.ManagerRead));
    }

    [Fact]
    public async Task A_stored_permission_that_is_not_registered_or_is_super_admin_only_is_not_granted()
    {
        _kit.Store.Grant(_admin, Guid.NewGuid(), "code", "test.removed", "roles.manage");

        var set = await _kit.Evaluator.GetPermissionsAsync(_admin, CancellationToken.None);

        Assert.Empty(set);
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin(_admin, mfa: true), "roles.manage"));
    }

    [Fact]
    public async Task A_sensitive_permission_needs_an_mfa_session()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Secret);

        Assert.Equal(AdminForbiddenReason.MfaRequired, await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Secret));
        Assert.Null(await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Secret, mfa: true));
    }

    [Fact]
    public async Task A_missing_sensitive_permission_is_missing_and_not_mfa() =>
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Secret));

    [Fact]
    public void Built_in_sets_come_from_code()
    {
        var all = _kit.Registry.Permissions.Keys.ToHashSet(StringComparer.Ordinal);

        Assert.True(_kit.Evaluator.BuiltInPermissions(AdminBuiltInRoleIds.SuperAdmin).SetEquals(all));
        Assert.True(_kit.Evaluator.BuiltInPermissions(AdminBuiltInRoleIds.Admin).SetEquals([AdminKitPermissions.AuditRead, AdminKitPermissions.SystemHealth, EvaluatorKit.Read, EvaluatorKit.ManagerRead]));
        Assert.True(_kit.Evaluator.BuiltInPermissions(AdminBuiltInRoleIds.Manager).SetEquals([EvaluatorKit.ManagerRead]));
        Assert.Empty(_kit.Evaluator.BuiltInPermissions(Guid.NewGuid()));
    }

    [Fact]
    public async Task Super_admin_has_every_permission_and_super_admin_only_ones_only_it_has()
    {
        var other = Guid.NewGuid();
        _kit.Store.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin).BuiltIn(other, AdminBuiltInRoleIds.Admin).BuiltIn(other, AdminBuiltInRoleIds.Manager);

        foreach (var permission in _kit.Registry.Permissions.Keys)
        {
            Assert.Null(await _kit.CheckAsync(Principals.Admin(_admin, mfa: true), permission, mfa: true));
        }

        Assert.All(AdminBuiltInModules.Permissions.Where(p => p.SuperAdminOnly), p => Assert.DoesNotContain(p.Name, _kit.Evaluator.BuiltInPermissions(AdminBuiltInRoleIds.Admin)));
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin(other, mfa: true), "roles.manage"));
    }

    [Fact]
    public async Task Outside_a_unit_the_set_comes_from_the_cache()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);

        await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read);
        _kit.Store.Clear(_admin);

        Assert.Null(await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read));
        Assert.Equal(1, _kit.Store.Reads);
    }

    [Fact]
    public async Task Inside_a_unit_the_set_comes_from_the_database_once_per_unit_and_not_from_the_cache()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);
        await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read);
        _kit.Store.Clear(_admin);

        var inUnit = await _kit.UnitOfWork.ExecuteAsync(async ct =>
        {
            var first = await _kit.Evaluator.CheckAsync(Principals.Admin(_admin), false, EvaluatorKit.Read, ct);
            var second = await _kit.Evaluator.CheckAsync(Principals.Admin(_admin), false, EvaluatorKit.Read, ct);
            Assert.Equal(first, second);
            return first;
        });

        Assert.Equal(AdminForbiddenReason.MissingPermission, inUnit);
        Assert.Equal(2, _kit.Store.Reads);

        // The read in the unit did not change the cache.
        Assert.Null(await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read));
        Assert.Equal(2, _kit.Store.Reads);
    }

    [Fact]
    public async Task Forget_in_unit_reads_the_database_again_in_the_same_unit()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);

        await _kit.UnitOfWork.ExecuteAsync(async ct =>
        {
            Assert.Null(await _kit.Evaluator.CheckAsync(Principals.Admin(_admin), false, EvaluatorKit.Read, ct));
            _kit.Store.Clear(_admin);
            _kit.Evaluator.ForgetInUnit(_admin);
            Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.Evaluator.CheckAsync(Principals.Admin(_admin), false, EvaluatorKit.Read, ct));
            return true;
        });
    }

    [Fact]
    public async Task A_read_that_started_before_a_role_change_does_not_put_the_old_set_in_the_cache()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);

        // The role change commits between the query and the store.
        _kit.Store.DuringRead = () =>
        {
            _kit.Store.DuringRead = null;
            _kit.Cache.Invalidate();
        };
        Assert.Null(await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read));

        Assert.False(_kit.Cache.TryGet(_admin, out _));
        _kit.Store.Clear(_admin);
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read));
    }

    [Fact]
    public async Task The_cache_entry_expires_after_ten_seconds()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);
        await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read);
        _kit.Store.Clear(_admin);

        _kit.Time.Now += TimeSpan.FromSeconds(9.9);
        Assert.Null(await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read));
        _kit.Time.Now += TimeSpan.FromSeconds(0.1);
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.CheckAsync(Principals.Admin(_admin), EvaluatorKit.Read));
    }

    [Fact]
    public async Task Page_rules_select_the_check()
    {
        _kit.Store.Custom(_admin, EvaluatorKit.Read);
        var admin = Principals.Admin(_admin);
        var anonymous = Principals.Anonymous();

        Assert.Null(await _kit.Evaluator.CheckPageAsync(anonymous, false, typeof(NotFound), CancellationToken.None));
        Assert.Equal(AdminForbiddenReason.NotSignedIn, await _kit.Evaluator.CheckPageAsync(anonymous, false, typeof(Dashboard), CancellationToken.None));
        Assert.Null(await _kit.Evaluator.CheckPageAsync(Principals.Admin("admin-1"), false, typeof(Dashboard), CancellationToken.None));
        Assert.Null(await _kit.Evaluator.CheckPageAsync(admin, false, typeof(ReadPage), CancellationToken.None));
        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.Evaluator.CheckPageAsync(admin, false, typeof(SecretPage), CancellationToken.None));
        Assert.Equal(AdminForbiddenReason.NotSignedIn, await _kit.Evaluator.CheckPageAsync(anonymous, false, typeof(ReadPage), CancellationToken.None));
    }

    [Theory]
    [InlineData(typeof(NoRulePage))]
    [InlineData(typeof(TwoRulesPage))]
    [InlineData(typeof(UnknownPermissionPage))]
    [InlineData(typeof(ModuleAnyAdminPage))]
    [InlineData(typeof(ModuleAnonymousPage))]
    [InlineData(typeof(InheritedAnonymousPage))]
    public async Task A_page_that_breaks_a_rule_is_denied(Type page)
    {
        _kit.Store.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin);

        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.Evaluator.CheckPageAsync(Principals.Admin(_admin, mfa: true), true, page, CancellationToken.None));
    }
}
