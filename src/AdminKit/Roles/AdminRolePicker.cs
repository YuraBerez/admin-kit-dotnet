using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.Localization;
using MudBlazor;

namespace AdminKit.Roles;

/// <summary>
/// The role picker for the admin detail and invitation pages (#4): one check box per role. A role
/// that the caller may not add or remove (E6, E8) is disabled, also when it is selected. Convenience
/// only: the page calls <see cref="IAdminRoleAssignmentService"/>, which checks every rule again.
/// Internal, so it is written in C# (a <c>.razor</c> component is public).
/// </summary>
internal sealed class AdminRolePicker : ComponentBase
{
    private IReadOnlyList<AdminAssignableRole>? _roles;

    /// <summary>The selected role IDs.</summary>
    [Parameter, EditorRequired]
    public IReadOnlySet<Guid> Selected { get; set; } = new HashSet<Guid>();

    /// <summary>Raised with the new selection after a check box changes.</summary>
    [Parameter]
    public EventCallback<IReadOnlySet<Guid>> SelectedChanged { get; set; }

    /// <summary>Disables every check box, for example while the page saves.</summary>
    [Parameter]
    public bool Disabled { get; set; }

    [Inject]
    private IAdminRoleAssignmentService Assignments { get; set; } = default!;

    [Inject]
    private IStringLocalizer<AdminKitStrings> L { get; set; } = default!;

    protected override async Task OnInitializedAsync() => _roles = await Assignments.ListAssignableAsync().ConfigureAwait(true);

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "class", "adminkit-role-picker");
        foreach (var role in _roles ?? [])
        {
            builder.OpenElement(2, "div");
            builder.SetKey(role.Id);
            builder.AddAttribute(3, "class", "adminkit-role-picker-item");
            builder.AddAttribute(4, "data-role", role.Id.ToString());
            builder.OpenComponent<MudCheckBox<bool>>(5);
            builder.AddComponentParameter(6, nameof(MudCheckBox<bool>.Value), Selected.Contains(role.Id));
            builder.AddComponentParameter(7, nameof(MudCheckBox<bool>.ValueChanged), EventCallback.Factory.Create<bool>(this, on => ToggleAsync(role.Id, on)));
            builder.AddComponentParameter(8, nameof(MudCheckBox<bool>.Label), role.Name);
            builder.AddComponentParameter(9, nameof(MudCheckBox<bool>.Disabled), Disabled || !role.Assignable);
            builder.CloseComponent();
            if (!role.Assignable)
            {
                builder.OpenComponent<MudText>(10);
                builder.AddComponentParameter(11, nameof(MudText.Typo), Typo.caption);
                builder.AddComponentParameter(12, nameof(MudText.HtmlTag), "span");
                builder.AddComponentParameter(13, nameof(MudText.Class), "adminkit-role-picker-locked");
                builder.AddComponentParameter(14, nameof(MudText.ChildContent), (RenderFragment)(b => b.AddContent(0, L["RolePickerLocked"].Value)));
                builder.CloseComponent();
            }

            builder.CloseElement();
        }

        builder.CloseElement();
    }

    private Task ToggleAsync(Guid roleId, bool on)
    {
        var selection = new HashSet<Guid>(Selected);
        if (on)
        {
            selection.Add(roleId);
        }
        else
        {
            selection.Remove(roleId);
        }

        return SelectedChanged.InvokeAsync(selection);
    }
}
