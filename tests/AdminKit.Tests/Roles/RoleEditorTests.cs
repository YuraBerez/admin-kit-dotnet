using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Modules;
using AdminKit.Roles;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using AdminKit.Tests.Resources;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Roles;

public sealed class RoleEditorTests : ShellTestContext
{
    private readonly FakeRoleService _roles = new();

    public RoleEditorTests()
    {
        Services.AddSingleton<IAdminRoleService>(_roles);
        var registry = EvaluatorKit.TestRegistry();
        _roles.Grantable.AddRange([registry.Find(EvaluatorKit.Read)!, registry.Find(EvaluatorKit.Secret)!]);
    }

    [Fact]
    public void The_picker_shows_only_the_permissions_that_the_caller_may_give_grouped_by_module()
    {
        var page = Render<RoleEditor>();

        Assert.Equal([EvaluatorKit.Read, EvaluatorKit.Secret], Shown(page));
        Assert.Equal("test", page.Find(".adminkit-picker-module h3").TextContent.Trim());
        Assert.Contains("Read test data", page.Find($"[data-permission='{EvaluatorKit.Read}']").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.Find($"[data-permission='{EvaluatorKit.Read}']").QuerySelectorAll(".adminkit-picker-sensitive"));
        Assert.Single(page.Find($"[data-permission='{EvaluatorKit.Secret}']").QuerySelectorAll(".adminkit-picker-sensitive"));
        Assert.Empty(page.FindAll("[data-action='delete']"));
    }

    [Fact]
    public void The_picker_shows_the_module_name_and_descriptions_from_the_module_strings_not_the_AdminKit_strings()
    {
        // "RoleSave" is also an AdminKit key ("Save"): the module text must win. A module without
        // strings shows its description as it is, also when it equals an AdminKit key.
        Services.AddSingleton(ModuleKit.Build(
            new LambdaModule("shop", b => b.UseStrings<ShopStrings>().AddPermission("shop.read", "RoleSave", AdminBuiltInRoles.None), "ModuleShop"),
            new LambdaModule("plain", b => b.AddPermission("plain.read", "RoleSave", AdminBuiltInRoles.None), "Plain module")));
        _roles.Grantable.Clear();
        _roles.Grantable.AddRange([new AdminPermissionDefinition("shop.read", "shop", "RoleSave"), new AdminPermissionDefinition("plain.read", "plain", "RoleSave")]);

        var page = Render<RoleEditor>();

        Assert.Equal(["Shop module", "Plain module"], page.FindAll(".adminkit-picker-module h3").Select(h => h.TextContent.Trim()));
        Assert.Contains("Read the shop orders", page.Find("[data-permission='shop.read']").TextContent, StringComparison.Ordinal);
        Assert.Contains("RoleSave", page.Find("[data-permission='plain.read']").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain(">Save<", page.Find("[data-permission='plain.read']").InnerHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void The_built_in_module_names_come_from_the_AdminKit_strings()
    {
        _roles.Grantable.Clear();
        _roles.Grantable.Add(AdminBuiltInModules.Permissions.Single(p => p.ModuleId == "settings"));

        var page = Render<RoleEditor>();

        Assert.Equal("Settings", page.Find(".adminkit-picker-module h3").TextContent.Trim());
        Assert.Contains("Manage the admin settings", page.Find("[data-permission='settings.manage']").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_picker_says_so_when_the_caller_may_give_nothing()
    {
        _roles.Grantable.Clear();

        var page = Render<RoleEditor>();

        Assert.Empty(Shown(page));
        Assert.Equal("There are no permissions that you can give to a role.", page.Find(".adminkit-picker-empty").TextContent.Trim());
    }

    [Fact]
    public void Save_creates_the_role_with_the_checked_permissions_and_opens_it()
    {
        var page = Render<RoleEditor>();

        page.Find(".adminkit-role-name input").Change("Support");
        page.Find($"[data-permission='{EvaluatorKit.Read}'] input").Change(true);
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        Assert.Equal(["create"], _roles.Calls);
        Assert.Equal("Support", _roles.LastWrite!.Value.Name);
        Assert.Equal([EvaluatorKit.Read], _roles.LastWrite.Value.Permissions);
        Assert.EndsWith("/roles/" + _roles.CreatedId, Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(AdminRoleError.NameTaken), "Support", null, "A role with the name Support already exists.")]
    [InlineData(nameof(AdminRoleError.NameReserved), "admin", null, "The name admin is reserved for a built-in role or a role defined in code.")]
    [InlineData(nameof(AdminRoleError.NameEmpty), null, null, "Enter a name.")]
    [InlineData(nameof(AdminRoleError.SuperAdminOnlyPermission), "roles.manage", null, "The permission roles.manage is for SuperAdmin only.")]
    [InlineData(nameof(AdminRoleError.Concurrency), "Support", null, "The role was changed by another admin. Reload the page.")]
    public void A_rule_error_shows_its_text_and_keeps_the_form(string error, string? detail, int? count, string text)
    {
        _roles.NextError = new AdminRoleException(Enum.Parse<AdminRoleError>(error), "x", detail, count);
        var page = Render<RoleEditor>();

        page.Find(".adminkit-role-name input").Change("Support");
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        Assert.Equal(text, page.Find(".adminkit-role-error").TextContent.Trim());
        Assert.Single(page.FindAll(".adminkit-form-actions .adminkit-button-primary"));
        Assert.Empty(_roles.Calls);
    }

    [Fact]
    public void A_denied_save_is_not_caught_so_the_layout_error_boundary_shows_it()
    {
        _roles.NextError = new AdminForbiddenException("roles.manage", AdminForbiddenReason.MfaRequired);
        var page = Render<RoleEditor>();

        var thrown = Assert.Throws<AdminForbiddenException>(() => page.Find(".adminkit-form-actions .adminkit-button-primary").Click());

        Assert.Equal(AdminForbiddenReason.MfaRequired, thrown.Reason);
    }

    [Fact]
    public void A_custom_role_is_editable_with_its_permissions_checked_and_saves_with_its_version()
    {
        var role = Custom(EvaluatorKit.Read, "gone.module_permission");

        var page = Render<RoleEditor>(p => p.Add(e => e.Id, role.Id));

        Assert.Equal("Support", page.Find("main h1, h1").TextContent.Trim());
        Assert.True(Checked(page, EvaluatorKit.Read));
        Assert.False(Checked(page, EvaluatorKit.Secret));
        Assert.Contains("gone.module_permission", page.Find(".adminkit-role-unknown").TextContent, StringComparison.Ordinal);

        page.Find($"[data-permission='{EvaluatorKit.Secret}'] input").Change(true);
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        Assert.Equal([$"update {role.Id} v7"], _roles.Calls);
        Assert.Equal([EvaluatorKit.Read, EvaluatorKit.Secret], _roles.LastWrite!.Value.Permissions.Order(StringComparer.Ordinal));
        Assert.Equal("The role was saved.", page.Find(".adminkit-role-saved").TextContent.Trim());
    }

    [Fact]
    public void A_custom_role_with_a_permission_that_the_caller_may_not_give_is_read_only()
    {
        // E5: the service refuses a save or delete of this role, so the form must not offer one
        // (and must not drop test.write from the list).
        var role = Custom(EvaluatorKit.Read, EvaluatorKit.Write);

        var page = Render<RoleEditor>(p => p.Add(e => e.Id, role.Id));

        Assert.Equal(
            "You cannot change or delete this role: it gives permissions that you do not have (test.write).",
            page.Find(".adminkit-role-stronger").TextContent.Trim());
        Assert.Equal([EvaluatorKit.Read, EvaluatorKit.Write], page.FindAll("li[data-permission]").Select(l => l.TextContent.Trim()));
        Assert.Empty(page.FindAll("input"));
        Assert.Empty(page.FindAll(".adminkit-form-actions .adminkit-button-primary"));
        Assert.Empty(page.FindAll("[data-action='delete']"));
        Assert.Empty(page.FindAll(".adminkit-role-source"));
    }

    [Fact]
    public void Stored_permissions_that_give_nothing_do_not_lock_the_role_and_show_in_the_note()
    {
        var role = Custom(EvaluatorKit.Read, "roles.manage", "gone.module_permission");

        var page = Render<RoleEditor>(p => p.Add(e => e.Id, role.Id));

        Assert.Single(page.FindAll(".adminkit-form-actions .adminkit-button-primary"));
        Assert.Empty(page.FindAll(".adminkit-role-stronger"));
        Assert.EndsWith("roles.manage, gone.module_permission", page.Find(".adminkit-role-unknown").TextContent.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void Delete_asks_first_then_deletes_and_goes_to_the_list()
    {
        var role = Custom(EvaluatorKit.Read);
        RenderDialogs();
        var page = Render<RoleEditor>(p => p.Add(e => e.Id, role.Id));

        page.Find("[data-action='delete']").Click();
        Assert.Equal("Delete the role Support? This cannot be undone.", DialogText());
        Answer(false);
        Assert.Empty(_roles.Calls);

        page.Find("[data-action='delete']").Click();
        Answer(true);

        page.WaitForAssertion(() => Assert.Equal([$"delete {role.Id} v7"], _roles.Calls));
        Assert.EndsWith("/roles", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void Delete_of_an_assigned_role_is_refused_with_the_number_of_admins()
    {
        var role = Custom(EvaluatorKit.Read);
        _roles.NextError = new AdminRoleException(AdminRoleError.Assigned, "x", role.Name, count: 3);
        RenderDialogs();
        var page = Render<RoleEditor>(p => p.Add(e => e.Id, role.Id));

        page.Find("[data-action='delete']").Click();
        Answer(true);

        page.WaitForAssertion(() => Assert.Equal("The role cannot be deleted: 3 admins have it. Remove it from them first.", page.Find(".adminkit-role-error").TextContent.Trim()));
        Assert.EndsWith("/", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AdminRoleKinds.BuiltIn, "Built in: AdminKit sets the permissions of this role. It cannot be changed.")]
    [InlineData(AdminRoleKinds.Code, "Defined in code: the application sets the permissions of this role. It cannot be changed here.")]
    public void Built_in_and_code_roles_are_read_only(string kind, string source)
    {
        var role = Add(new AdminRoleDetails(Guid.NewGuid(), "Auditor", null, kind, 1, false, false, ["roles.manage", EvaluatorKit.Read], 2));

        var page = Render<RoleEditor>(p => p.Add(e => e.Id, role.Id));

        Assert.Equal(source, page.Find(".adminkit-role-source").TextContent.Trim());
        Assert.Equal("Admins with this role: 2", page.Find(".adminkit-role-admins").TextContent.Trim());
        Assert.Equal(["Roles", "test"], page.FindAll(".adminkit-picker-module h3").Select(h => h.TextContent.Trim()));
        Assert.Equal(["roles.manage", EvaluatorKit.Read], page.FindAll("li[data-permission]").Select(l => l.TextContent.Trim()));
        Assert.Empty(page.FindAll("input"));
        Assert.Empty(page.FindAll(".adminkit-form-actions .adminkit-button-primary"));
        Assert.Empty(page.FindAll("[data-action='delete']"));
        Assert.Empty(page.FindAll("[data-action='convert']"));
    }

    [Fact]
    public void A_code_role_removed_from_code_can_be_converted_or_deleted()
    {
        var role = Add(new AdminRoleDetails(Guid.NewGuid(), "Auditor", null, AdminRoleKinds.Code, 4, true, false, [], 1));
        var page = Render<RoleEditor>(p => p.Add(e => e.Id, role.Id));

        Assert.Single(page.FindAll(".adminkit-role-removed"));
        Assert.Single(page.FindAll("[data-action='delete']"));
        Assert.Empty(page.FindAll(".adminkit-form-actions .adminkit-button-primary"));

        page.Find("[data-action='convert']").Click();

        Assert.Equal([$"convert {role.Id} v4"], _roles.Calls);
    }

    [Fact]
    public void An_unknown_role_says_that_it_does_not_exist()
    {
        var page = Render<RoleEditor>(p => p.Add(e => e.Id, Guid.NewGuid()));

        Assert.Equal("The role does not exist. It was maybe deleted.", page.Find(".adminkit-role-not-found").TextContent.Trim());
        Assert.Empty(page.FindAll(".adminkit-form-actions .adminkit-button-primary"));
    }

    private AdminRoleDetails Custom(params string[] permissions) =>
        Add(new AdminRoleDetails(Guid.NewGuid(), "Support", "Answers tickets", AdminRoleKinds.Custom, 7, false, false, permissions, 0));

    private AdminRoleDetails Add(AdminRoleDetails role)
    {
        _roles.Details[role.Id] = role;
        return role;
    }

    private static List<string?> Shown(IRenderedComponent<RoleEditor> page) =>
        [.. page.FindAll(".adminkit-picker-permission").Select(e => e.GetAttribute("data-permission"))];

    private static bool Checked(IRenderedComponent<RoleEditor> page, string permission) =>
        page.Find($"[data-permission='{permission}'] input").HasAttribute("checked");
}
