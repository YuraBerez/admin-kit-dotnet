using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace AdminKit.Shell;

/// <summary>
/// Renders one module part (a dashboard widget or a user tab) in its own error boundary. An
/// exception in the part (in a lifecycle method, in its render or in an event handler) is logged
/// with the module ID, and the part shows a general error text; the page, the other parts and the
/// circuit stay. The details go to the log only. Not a contract.
/// </summary>
internal sealed partial class AdminSlot : ErrorBoundaryBase
{
    /// <summary>The ID of the module that registered the part, for the log.</summary>
    [Parameter]
    [EditorRequired]
    public string ModuleId { get; set; } = string.Empty;

    /// <summary>The component of the part.</summary>
    [Parameter]
    [EditorRequired]
    public Type Component { get; set; } = default!;

    /// <summary>The parameters of the component, or null.</summary>
    [Parameter]
    public IDictionary<string, object>? Parameters { get; set; }

    [Inject]
    private ILogger<AdminSlot> Logger { get; set; } = default!;

    [Inject]
    private IStringLocalizer<AdminKitStrings> L { get; set; } = default!;

    /// <inheritdoc />
    protected override Task OnErrorAsync(Exception exception)
    {
        LogPartFailed(Logger, ModuleId, Component.FullName, exception);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (CurrentException is null)
        {
            builder.OpenComponent<DynamicComponent>(0);
            builder.AddComponentParameter(1, nameof(DynamicComponent.Type), Component);
            builder.AddComponentParameter(2, nameof(DynamicComponent.Parameters), Parameters);
            builder.CloseComponent();
            return;
        }

        builder.OpenComponent<MudAlert>(3);
        builder.AddComponentParameter(4, nameof(MudAlert.Severity), Severity.Error);
        builder.AddComponentParameter(5, nameof(MudAlert.Class), "adminkit-slot-error");
        builder.AddComponentParameter(6, nameof(MudAlert.ChildContent), (RenderFragment)(b => b.AddContent(0, L["SlotError"].Value)));
        builder.CloseComponent();
    }

    [LoggerMessage(EventId = 111, Level = LogLevel.Error, Message = "The part {Component} of the module '{ModuleId}' threw an exception. It shows a general error text.")]
    private static partial void LogPartFailed(ILogger logger, string moduleId, string? component, Exception exception);
}
