using AdminKit.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdminKit.Entities;

/// <summary>
/// The cell of a reference value in the list and the detail page: a link to the target row for an
/// admin who may read the target (<see cref="AdminEntityLink"/> checks it), the short key for an admin
/// who may not, and a muted "(deleted)" text when the target row was not found. A target that is not a
/// registered entity has no page to link to: plain text.
/// </summary>
internal static class AdminEntityReferenceCell
{
    public static RenderFragment Render(AdminEntityMember member, AdminEntityDisplay display, string text) => builder =>
    {
        if (display.Text is null && !display.Hidden)
        {
            Span(builder, "adminkit-entity-ref-deleted", text);
        }
        else if (member.Reference?.Target is { } target)
        {
            builder.OpenComponent<AdminEntityLink>(0);
            builder.AddComponentParameter(1, nameof(AdminEntityLink.EntityKey), target.Key);
            builder.AddComponentParameter(2, nameof(AdminEntityLink.Id), AdminEntityValues.Invariant(display.Key) ?? string.Empty);
            builder.AddComponentParameter(3, nameof(AdminEntityLink.Text), display.Text);
            builder.CloseComponent();
        }
        else
        {
            builder.AddContent(4, text);
        }
    };

    private static void Span(RenderTreeBuilder builder, string css, string text)
    {
        builder.OpenElement(5, "span");
        builder.AddAttribute(6, "class", css);
        builder.AddContent(7, text);
        builder.CloseElement();
    }
}
