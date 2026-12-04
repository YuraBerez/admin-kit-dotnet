using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Shell;

namespace AdminKit.Tests.Authorization;

public sealed class AdminPermissionRegistryTests
{
    [Fact]
    public void The_built_in_permissions_and_pages_are_valid()
    {
        var registry = AdminPermissionRegistry.Build(AdminBuiltInModules.Permissions, []);

        Assert.Empty(registry.Errors);
        Assert.Equal(["admins.manage", "roles.manage", "settings.manage"], registry.Permissions.Keys.Order(StringComparer.Ordinal));
        Assert.All(registry.Permissions.Values, p => Assert.True(p.Sensitive && p.SuperAdminOnly && p.GrantTo == AdminBuiltInRoles.None));
    }

    [Fact]
    public void Every_routable_AdminKit_page_has_an_access_rule()
    {
        var registry = AdminPermissionRegistry.Build(AdminBuiltInModules.Permissions, []);
        var pages = AdminPageScanner.RoutableComponents(typeof(AdminApp).Assembly).ToList();

        Assert.NotEmpty(pages);
        Assert.All(pages, p => Assert.True(registry.Pages.ContainsKey(p), $"{p.FullName} has no access rule."));
        Assert.Equal(AdminPageAccess.AnyAdmin, registry.Pages[typeof(Dashboard)].Access);
        Assert.Equal(AdminPageAccess.AnyAdmin, registry.Pages[typeof(AccessDenied)].Access);
        Assert.Equal(AdminPageAccess.Anonymous, registry.Pages[typeof(NotFound)].Access);
    }

    [Fact]
    public void Only_the_not_found_page_and_the_sign_in_pages_are_anonymous()
    {
        var registry = AdminPermissionRegistry.Build(AdminBuiltInModules.Permissions, []);

        Assert.Equal(
            new[] { typeof(Login), typeof(LoginEnroll), typeof(LoginMfa), typeof(LoginRecovery), typeof(Logout), typeof(NotFound) }.Select(t => t.Name).Order(),
            registry.Pages.Values.Where(p => p.Access == AdminPageAccess.Anonymous).Select(p => p.Page.Name).Order());
    }

    [Theory]
    [InlineData("Audit.read", "audit", "is not valid")]
    [InlineData("audit", "audit", "is not valid")]
    [InlineData("audit.read", "billing", "must start with its module ID 'billing.'")]
    public void A_bad_name_is_an_error(string name, string module, string error)
    {
        var registry = AdminPermissionRegistry.Build([new(name, module, "Description")], []);

        Assert.Contains(registry.Errors, e => e.Contains($"'{name}'", StringComparison.Ordinal) && e.Contains(error, StringComparison.Ordinal));
        Assert.Null(registry.Find(name));
    }

    [Fact]
    public void A_name_registered_twice_names_both_modules()
    {
        var registry = AdminPermissionRegistry.Build([.. AdminBuiltInModules.Permissions, new("audit.read", "audit", "One"), new("audit.read", "audit", "Two")], []);

        var error = Assert.Single(registry.Errors);
        Assert.Contains("'audit.read' is registered twice (modules 'audit' and 'audit')", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_built_in_name_registered_again_is_an_error()
    {
        var registry = AdminPermissionRegistry.Build([.. AdminBuiltInModules.Permissions, new("roles.manage", "roles", "Again")], []);

        Assert.Contains(registry.Errors, e => e.Contains("'roles.manage' is registered twice", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_description_is_an_error(string description)
    {
        var registry = AdminPermissionRegistry.Build([.. AdminBuiltInModules.Permissions, new("audit.read", "audit", description)], []);

        Assert.Contains("'audit.read' has no description", Assert.Single(registry.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void Super_admin_only_with_a_grant_is_an_error()
    {
        var registry = AdminPermissionRegistry.Build([.. AdminBuiltInModules.Permissions, new("audit.read", "audit", "Read", AdminBuiltInRoles.Admin, SuperAdminOnly: true)], []);

        Assert.Contains("'audit.read' is for SuperAdmin only", Assert.Single(registry.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_problem_is_listed()
    {
        var registry = AdminPermissionRegistry.Build(
            [.. AdminBuiltInModules.Permissions, new("Bad", "bad", "x"), new("audit.read", "audit", ""), new("audit.read", "audit", "x"), new("audit.write", "audit", "x", AdminBuiltInRoles.Manager, SuperAdminOnly: true)],
            []);

        Assert.Equal(3, registry.Errors.Count);
    }

    [Fact]
    public void A_page_assembly_is_scanned_and_every_bad_page_is_listed_with_its_type_and_route()
    {
        var registry = AdminPermissionRegistry.Build([.. AdminBuiltInModules.Permissions, .. EvaluatorKit.TestPermissions], [typeof(ReadPage).Assembly]);

        Assert.Equal(typeof(ReadPage).Assembly, registry.PageAssemblies[1]);
        Assert.Equal(AdminPageAccess.Permission, registry.Pages[typeof(ReadPage)].Access);
        Assert.Equal(EvaluatorKit.Read, registry.Pages[typeof(ReadPage)].Permission);
        foreach (var bad in new[] { typeof(NoRulePage), typeof(TwoRulesPage), typeof(UnknownPermissionPage), typeof(ModuleAnyAdminPage), typeof(ModuleAnonymousPage), typeof(HostAuthorizePage), typeof(MixedAuthorizePage), typeof(InheritedAnonymousPage) })
        {
            Assert.False(registry.Pages.ContainsKey(bad));
            Assert.Contains(registry.Errors, e => e.Contains(bad.FullName!, StringComparison.Ordinal) && e.Contains("'/t/", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(typeof(NoRulePage), "has no [AdminPermission")]
    [InlineData(typeof(TwoRulesPage), "has more than one of")]
    [InlineData(typeof(UnknownPermissionPage), "'test.unknown', which is not registered")]
    [InlineData(typeof(ModuleAnyAdminPage), "Only AdminKit's own pages can be open to every admin")]
    [InlineData(typeof(ModuleAnonymousPage), "Only AdminKit's own pages can be anonymous")]
    [InlineData(typeof(HostAuthorizePage), "has an [Authorize] attribute")]
    [InlineData(typeof(MixedAuthorizePage), "has an [Authorize] attribute")]
    [InlineData(typeof(InheritedAnonymousPage), "Only AdminKit's own pages can be anonymous")]
    [InlineData(typeof(InheritedAnonymousPage), "has more than one of")]
    public void Page_rules(Type page, string error)
    {
        var errors = new List<string>();
        var registry = EvaluatorKit.TestRegistry();

        Assert.Null(AdminPageScanner.Read(page, registry.Find, errors));
        Assert.Contains(errors, e => e.Contains(error, StringComparison.Ordinal));
    }

    [Fact]
    public void The_validator_fails_the_options_with_every_error()
    {
        var registry = AdminPermissionRegistry.Build([.. AdminBuiltInModules.Permissions, new("Bad", "bad", "x"), new("audit.read", "audit", "")], []);

        var result = new AdminPermissionValidator(AdminModuleCatalog.Build([], null), registry).Validate(null, new AdminKitOptions());

        Assert.True(result.Failed);
        Assert.Equal(2, result.Failures!.Count());
        Assert.True(new AdminPermissionValidator(AdminModuleCatalog.Build([], null), AdminPermissionRegistry.Build(AdminBuiltInModules.Permissions, [])).Validate(null, new AdminKitOptions()).Succeeded);
    }
}
