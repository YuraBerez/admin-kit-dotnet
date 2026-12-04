using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Roles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdminKit.Shell;

/// <summary>
/// Renders the page of a route when the evaluator allows it, else the access-denied content in
/// the admin layout. An admin that is not signed in gets a full reload to the login page.
/// It replaces <c>AuthorizeRouteView</c>, which ignores the requirement of
/// <see cref="AdminPermissionAttribute"/> (spike P1).
/// <para>
/// It checks the shown page again after a committed role change (<see cref="AdminPermissionsChanged"/>)
/// and after a denied action (<see cref="AdminPageCheck"/>, from the database). A page that is no
/// longer allowed shows the access-denied content; an allowed page is not rendered again.
/// </para>
/// </summary>
internal sealed class AdminRouteView : ComponentBase, IDisposable
{
    private RouteData? _shown;
    private AdminForbiddenReason? _reason;

    [Parameter, EditorRequired]
    public RouteData RouteData { get; set; } = default!;

    [Inject]
    private AdminAuthorization Authorization { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    [Inject]
    private AdminPermissionsChanged Changes { get; set; } = default!;

    [Inject]
    private AdminPageCheck PageCheck { get; set; } = default!;

    [Inject]
    private AdminUnitOfWork UnitOfWork { get; set; } = default!;

    public void Dispose()
    {
        Changes.Changed -= OnPermissionsChanged;
        PageCheck.Requested -= OnCheckRequested;
    }

    protected override void OnInitialized()
    {
        Changes.Changed += OnPermissionsChanged;
        PageCheck.Requested += OnCheckRequested;
    }

    protected override async Task OnParametersSetAsync()
    {
        var routeData = RouteData;
        var reason = await Authorization.CheckPageAsync(routeData.PageType).ConfigureAwait(true);
        if (!ReferenceEquals(routeData, RouteData))
        {
            // A newer navigation runs its own check.
            return;
        }

        if (reason is AdminForbiddenReason.NotSignedIn or AdminForbiddenReason.MfaRequired)
        {
            // Sign in, or confirm a code on the step-up page; both come back to this page.
            var returnUrl = new Uri(Navigation.Uri).PathAndQuery;
            var page = reason == AdminForbiddenReason.NotSignedIn ? "login" : "step-up";
            Navigation.NavigateTo(page + "?ReturnUrl=" + Uri.EscapeDataString(returnUrl), forceLoad: true);
            return;
        }

        _shown = routeData;
        _reason = reason;
    }

    // Raised on the thread of the commit, maybe of another circuit: back to this renderer.
    private void OnPermissionsChanged(object? sender, AdminRoleEvent change) =>
        _ = InvokeAsync(() => RecheckAsync(database: false));

    private void OnCheckRequested(object? sender, EventArgs e) =>
        _ = InvokeAsync(() => RecheckAsync(database: true));

    private async Task RecheckAsync(bool database)
    {
        if (_shown is not { } shown)
        {
            return;
        }

        // In a unit the evaluator reads the database (no cache), as a write does.
        var reason = database
            ? await UnitOfWork.ExecuteAsync(ct => Authorization.CheckPageAsync(shown.PageType, ct)).ConfigureAwait(true)
            : await Authorization.CheckPageAsync(shown.PageType).ConfigureAwait(true);
        if (!ReferenceEquals(shown, _shown) || reason == _reason)
        {
            return;
        }

        if (reason == AdminForbiddenReason.NotSignedIn)
        {
            Navigation.NavigateTo("login", forceLoad: true);
            return;
        }

        if (reason == AdminForbiddenReason.MfaRequired)
        {
            Navigation.NavigateTo("step-up?ReturnUrl=" + Uri.EscapeDataString(new Uri(Navigation.Uri).PathAndQuery), forceLoad: true);
            return;
        }

        _reason = reason;
        StateHasChanged();
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (_shown is null)
        {
            return;
        }

        if (_reason is null)
        {
            builder.OpenComponent<RouteView>(0);
            builder.AddComponentParameter(1, nameof(RouteView.RouteData), _shown);
            builder.AddComponentParameter(2, nameof(RouteView.DefaultLayout), typeof(AdminLayout));
            builder.CloseComponent();
            return;
        }

        var mfa = _reason == AdminForbiddenReason.MfaRequired;
        builder.OpenComponent<LayoutView>(3);
        builder.AddComponentParameter(4, nameof(LayoutView.Layout), typeof(AdminLayout));
        builder.AddComponentParameter(5, nameof(LayoutView.ChildContent), (RenderFragment)(content =>
        {
            content.OpenElement(0, "div");
            content.AddAttribute(1, "class", "adminkit-route-denied");
            content.OpenComponent<AccessDenied>(2);
            content.AddComponentParameter(3, nameof(AccessDenied.MfaRequired), mfa);
            content.CloseComponent();
            content.CloseElement();
        }));
        builder.CloseComponent();
    }
}
