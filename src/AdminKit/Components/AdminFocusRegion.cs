using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdminKit.Components;

/// <summary>
/// A region that takes the focus (and scrolls into view) when it first renders, so a panel that opens
/// below the fold is seen and read by a screen reader. Internal: a C# component, so it is not public.
/// </summary>
internal sealed class AdminFocusRegion : ComponentBase
{
    private ElementReference _element;

    [Parameter]
    public string? Label { get; set; }

    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "section");
        builder.AddAttribute(1, "tabindex", "-1");
        builder.AddAttribute(2, "role", "region");
        builder.AddAttribute(3, "aria-label", Label);
        builder.AddAttribute(4, "class", Class);
        builder.AddElementReferenceCapture(5, e => _element = e);
        builder.AddContent(6, ChildContent);
        builder.CloseElement();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            try
            {
                await _element.FocusAsync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or Microsoft.JSInterop.JSException or TaskCanceledException)
            {
                // No browser (a prerender) or the circuit is gone: the panel stays where it is.
            }
        }
    }
}
