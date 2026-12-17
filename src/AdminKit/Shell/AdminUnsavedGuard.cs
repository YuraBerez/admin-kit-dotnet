using AdminKit.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Localization;

namespace AdminKit.Shell;

/// <summary>
/// The unsaved-changes guard of a form. While <see cref="Dirty"/> is true, a click on a link or a back
/// button asks "Leave without saving?" (Stay or Leave), and Blazor registers the browser
/// <c>beforeunload</c> prompt for a tab close or a link outside the app (the browser shows its own
/// text). The form calls <see cref="Release"/> before it navigates after a save: the guard then needs
/// no parent render to see that the change is saved. A lost circuit drops this component with the
/// form, so a reconnect starts without a guard. Internal: no host contract.
/// </summary>
internal sealed class AdminUnsavedGuard : ComponentBase
{
    private bool _released;
    private bool _asking;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    [Inject]
    private AdminConfirmDialog Confirm { get; set; } = default!;

    [Inject]
    private IStringLocalizer<AdminKitStrings> L { get; set; } = default!;

    /// <summary>True while the form has changes that are not saved.</summary>
    [Parameter]
    public bool Dirty { get; set; }

    /// <summary>True while a navigation asks for a confirm.</summary>
    public bool Active => Dirty && !_released;

    /// <summary>Turns the guard off now. The form calls it after a save, right before it navigates.</summary>
    public void Release()
    {
        _released = true;
        _ = InvokeAsync(StateHasChanged);
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        // A form that is clean again (reloaded) is guarded again at its next change.
        if (!Dirty)
        {
            _released = false;
        }
    }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenComponent<NavigationLock>(0);
        builder.AddComponentParameter(1, nameof(NavigationLock.OnBeforeInternalNavigation), EventCallback.Factory.Create<LocationChangingContext>(this, BeforeAsync));
        builder.AddComponentParameter(2, nameof(NavigationLock.ConfirmExternalNavigation), Active);
        builder.CloseComponent();
    }

    private async Task BeforeAsync(LocationChangingContext context)
    {
        if (!Active)
        {
            return;
        }

        // Prevent first, then ask: the call must come before the first await.
        context.PreventNavigation();
        if (_asking)
        {
            return;
        }

        _asking = true;
        bool leave;
        try
        {
            leave = await Confirm.ConfirmAsync(L["GuardTitle"], L["GuardMessage"], L["GuardLeave"], destructive: true, cancelText: L["GuardStay"]);
        }
        finally
        {
            _asking = false;
        }

        if (leave)
        {
            _released = true;
            Navigation.NavigateTo(context.TargetLocation);
        }
    }
}
