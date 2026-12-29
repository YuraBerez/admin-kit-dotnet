using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using MudBlazor;

namespace AdminKit.Components;

/// <summary>The body and the buttons of <see cref="AdminConfirmDialog"/>. Internal: a C# component, so it is not public.</summary>
internal sealed class AdminConfirmDialogContent : ComponentBase
{
    [CascadingParameter]
    private IMudDialogInstance Dialog { get; set; } = default!;

    [Parameter]
    public string Message { get; set; } = string.Empty;

    [Parameter]
    public string ConfirmText { get; set; } = string.Empty;

    [Parameter]
    public string CancelText { get; set; } = string.Empty;

    [Parameter]
    public bool Destructive { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<MudDialog>(0);
        builder.AddComponentParameter(1, nameof(MudDialog.Class), "adminkit-confirm");
        builder.AddComponentParameter(3, nameof(MudDialog.DialogContent), (RenderFragment)(b =>
        {
            b.OpenComponent<MudText>(0);
            b.AddComponentParameter(1, nameof(MudText.Class), "adminkit-confirm-message");
            b.AddComponentParameter(2, nameof(MudText.ChildContent), (RenderFragment)(t => t.AddContent(0, Message)));
            b.CloseComponent();
        }));
        builder.AddComponentParameter(2, nameof(MudDialog.DialogActions), (RenderFragment)(b =>
        {
            b.OpenComponent<AdminButton>(0);
            b.AddComponentParameter(1, nameof(AdminButton.Kind), AdminButtonKind.Quiet);
            b.AddComponentParameter(2, nameof(AdminButton.OnClick), EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, () => Dialog.Cancel()));
            b.AddComponentParameter(3, nameof(AdminButton.ChildContent), (RenderFragment)(t => t.AddContent(0, CancelText)));
            b.CloseComponent();
            b.OpenComponent<AdminButton>(10);
            b.AddComponentParameter(11, nameof(AdminButton.Kind), Destructive ? AdminButtonKind.Danger : AdminButtonKind.Primary);
            b.AddComponentParameter(12, nameof(AdminButton.OnClick), EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, () => Dialog.Close(DialogResult.Ok(true))));
            b.AddComponentParameter(13, nameof(AdminButton.ChildContent), (RenderFragment)(t => t.AddContent(0, ConfirmText)));
            b.CloseComponent();
        }));
        builder.CloseComponent();
    }
}
