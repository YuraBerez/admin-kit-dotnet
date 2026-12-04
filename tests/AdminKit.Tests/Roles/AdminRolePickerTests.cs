using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Roles;
using AdminKit.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Roles;

public sealed class AdminRolePickerTests : ShellTestContext
{
    private readonly FakeAssignmentService _assignments = new();
    private readonly Guid _support = Guid.NewGuid();

    public AdminRolePickerTests()
    {
        Services.AddSingleton<IAdminRoleAssignmentService>(_assignments);
        _assignments.Roles.AddRange(
        [
            new(AdminBuiltInRoleIds.SuperAdmin, "SuperAdmin", AdminRoleKinds.BuiltIn, null, Assignable: false),
            new(AdminBuiltInRoleIds.Manager, "Manager", AdminRoleKinds.BuiltIn, null, Assignable: true),
            new(_support, "Support", AdminRoleKinds.Custom, null, Assignable: true),
        ]);
    }

    [Fact]
    public void A_role_that_the_caller_may_not_give_or_take_is_disabled_also_when_selected()
    {
        var picker = Render<AdminRolePicker>(p => p.Add(r => r.Selected, new HashSet<Guid> { AdminBuiltInRoleIds.SuperAdmin }));

        Assert.Equal(["SuperAdmin", "Manager", "Support"], picker.FindAll(".adminkit-role-picker-item label").Select(l => l.TextContent.Trim()));
        Assert.True(Input(picker, AdminBuiltInRoleIds.SuperAdmin).HasAttribute("disabled"));
        Assert.False(Input(picker, AdminBuiltInRoleIds.Manager).HasAttribute("disabled"));
        Assert.Equal("You cannot add or remove this role.", Item(picker, AdminBuiltInRoleIds.SuperAdmin).QuerySelector(".adminkit-role-picker-locked")!.TextContent.Trim());
        Assert.Null(Item(picker, _support).QuerySelector(".adminkit-role-picker-locked"));
    }

    [Fact]
    public void A_change_raises_the_new_selection()
    {
        IReadOnlySet<Guid>? raised = null;
        var picker = Render<AdminRolePicker>(p => p
            .Add(r => r.Selected, new HashSet<Guid> { AdminBuiltInRoleIds.Manager })
            .Add(r => r.SelectedChanged, s => raised = s));

        Input(picker, _support).Change(true);
        Assert.Equal(new HashSet<Guid> { AdminBuiltInRoleIds.Manager, _support }, raised);

        Input(picker, AdminBuiltInRoleIds.Manager).Change(false);
        Assert.Equal(new HashSet<Guid>(), raised);
    }

    [Fact]
    public void Disabled_disables_every_role()
    {
        var picker = Render<AdminRolePicker>(p => p.Add(r => r.Selected, new HashSet<Guid>()).Add(r => r.Disabled, true));

        Assert.All(picker.FindAll("input"), i => Assert.True(i.HasAttribute("disabled")));
    }

    private static AngleSharp.Dom.IElement Item(IRenderedComponent<AdminRolePicker> picker, Guid role) => picker.Find($"[data-role='{role}']");

    private static AngleSharp.Dom.IElement Input(IRenderedComponent<AdminRolePicker> picker, Guid role) => picker.Find($"[data-role='{role}'] input");
}
