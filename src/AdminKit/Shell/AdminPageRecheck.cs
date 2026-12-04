using Microsoft.AspNetCore.Components;

namespace AdminKit.Shell;

/// <summary>
/// Rendered by the layout's error content for a denied action: asks the route view to check the
/// current page again (<see cref="AdminPageCheck"/>). It renders nothing.
/// </summary>
internal sealed class AdminPageRecheck : ComponentBase
{
    [Inject]
    private AdminPageCheck PageCheck { get; set; } = default!;

    protected override void OnInitialized() => PageCheck.Request();
}
