using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Roles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using MudBlazor;

namespace AdminKit.Shell;

/// <summary>
/// The tabs that modules add to the user detail page (<see cref="IAdminModuleBuilder.AddUserTab{TComponent}"/>).
/// The user detail page places it. It shows the tabs whose user type is null or the type of
/// <see cref="User"/> and whose permission the admin has, in catalog order (order, title key,
/// module order). A tab without the permission is not rendered at all. Only the selected tab's
/// component is created, in its own <see cref="AdminSlot"/>. Without a visible tab it renders
/// nothing. It filters again after a committed role change. Not a contract.
/// </summary>
internal sealed class AdminUserTabs : ComponentBase, IDisposable
{
    private List<AdminUserTabEntry> _tabs = [];
    private AdminUserTabEntry? _selected;

    /// <summary>The user of the page.</summary>
    [Parameter]
    [EditorRequired]
    public AdminUserRef User { get; set; } = default!;

    [Inject]
    private AdminModuleCatalog Catalog { get; set; } = default!;

    [Inject]
    private AdminAuthorization Access { get; set; } = default!;

    [Inject]
    private AdminModuleStrings ModuleText { get; set; } = default!;

    [Inject]
    private AdminPermissionsChanged Changes { get; set; } = default!;

    /// <summary>Stops the filter after role changes.</summary>
    public void Dispose() => Changes.Changed -= OnPermissionsChanged;

    /// <inheritdoc />
    protected override void OnInitialized() => Changes.Changed += OnPermissionsChanged;

    /// <inheritdoc />
    protected override Task OnParametersSetAsync()
    {
        ArgumentNullException.ThrowIfNull(User);
        return FilterAsync();
    }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (_tabs.Count == 0)
        {
            return;
        }

        var active = _selected is null ? 0 : Math.Max(0, IndexOf(_selected));
        builder.OpenComponent<MudTabs>(0);
        builder.AddComponentParameter(1, nameof(MudTabs.Class), "adminkit-user-tabs");
        builder.AddComponentParameter(2, nameof(MudTabs.ActivePanelIndex), active);
        builder.AddComponentParameter(3, nameof(MudTabs.ActivePanelIndexChanged), EventCallback.Factory.Create<int>(this, Select));
        builder.AddComponentParameter(4, nameof(MudTabs.ChildContent), (RenderFragment)(panels =>
        {
            for (var i = 0; i < _tabs.Count; i++)
            {
                var tab = _tabs[i];
                panels.OpenComponent<MudTabPanel>(0);
                panels.SetKey(tab);
                panels.AddComponentParameter(1, nameof(MudTabPanel.Text), ModuleText.Text(tab.Tab.Title, tab.Module.Strings));
                if (i == active)
                {
                    panels.AddComponentParameter(2, nameof(MudTabPanel.ChildContent), Slot(tab));
                }

                panels.CloseComponent();
            }
        }));
        builder.CloseComponent();
    }

    private RenderFragment Slot(AdminUserTabEntry tab) => slot =>
    {
        slot.OpenComponent<AdminSlot>(0);
        slot.SetKey((tab, User));
        slot.AddComponentParameter(1, nameof(AdminSlot.ModuleId), tab.Module.Id);
        slot.AddComponentParameter(2, nameof(AdminSlot.Component), tab.Tab.Component);
        slot.AddComponentParameter(3, nameof(AdminSlot.Parameters), new Dictionary<string, object> { ["User"] = User });
        slot.CloseComponent();
    };

    private void Select(int index) => _selected = index >= 0 && index < _tabs.Count ? _tabs[index] : null;

    private int IndexOf(AdminUserTabEntry tab)
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            if (ReferenceEquals(_tabs[i], tab))
            {
                return i;
            }
        }

        return -1;
    }

    private async Task FilterAsync()
    {
        var visible = new List<AdminUserTabEntry>();
        foreach (var tab in Catalog.UserTabs)
        {
            if ((tab.Tab.UserType is null || string.Equals(tab.Tab.UserType, User.UserType, StringComparison.Ordinal))
                && await Access.HasPermissionAsync(tab.Tab.Permission))
            {
                visible.Add(tab);
            }
        }

        _tabs = visible;
        if (_selected is not null && IndexOf(_selected) < 0)
        {
            _selected = null;
        }
    }

    private void OnPermissionsChanged(object? sender, AdminRoleEvent change) => _ = InvokeAsync(async () =>
    {
        await FilterAsync();
        StateHasChanged();
    });
}
