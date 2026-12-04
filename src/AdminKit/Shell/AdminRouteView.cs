using AdminKit.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdminKit.Shell;

/// <summary>
/// Renders the page of a route when the evaluator allows it, else the access-denied content in
/// the admin layout. An admin that is not signed in gets a full reload to the login page.
/// It replaces <c>AuthorizeRouteView</c>, which ignores the requirement of
/// <see cref="AdminPermissionAttribute"/> (spike P1).
/// </summary>
internal sealed class AdminRouteView : ComponentBase
{
    private RouteData? _shown;
    private AdminForbiddenReason? _reason;

    [Parameter, EditorRequired]
    public RouteData RouteData { get; set; } = default!;

    [Inject]
    private AdminAuthorization Authorization { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    protected override async Task OnParametersSetAsync()
    {
        var routeData = RouteData;
        var reason = await Authorization.CheckPageAsync(routeData.PageType).ConfigureAwait(true);
        if (!ReferenceEquals(routeData, RouteData))
        {
            // A newer navigation runs its own check.
            return;
        }

        if (reason == AdminForbiddenReason.NotSignedIn)
        {
            var returnUrl = new Uri(Navigation.Uri).PathAndQuery;
            Navigation.NavigateTo("login?ReturnUrl=" + Uri.EscapeDataString(returnUrl), forceLoad: true);
            return;
        }

        _shown = routeData;
        _reason = reason;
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
