using Microsoft.AspNetCore.Components;

namespace AdminKit.Shell;

/// <summary>
/// Sends the browser to the step-up page with the current page as the return URL (full load, so
/// the new cookie applies). The layout renders it when an action needs a session with MFA.
/// Internal, so it is written in C# and rendered by type.
/// </summary>
internal sealed class AdminStepUpRedirect : ComponentBase
{
    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    protected override void OnInitialized() =>
        Navigation.NavigateTo("step-up?ReturnUrl=" + Uri.EscapeDataString(new Uri(Navigation.Uri).PathAndQuery), forceLoad: true);
}
