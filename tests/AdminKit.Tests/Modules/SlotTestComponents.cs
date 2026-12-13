using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace AdminKit.Tests.Modules;

/// <summary>Counts the instances of each slot component that the renderer created.</summary>
public sealed class SlotInstances
{
    private readonly Dictionary<Type, int> _counts = [];

    public int this[Type type] => _counts.GetValueOrDefault(type);

    public void Created(Type type) => _counts[type] = this[type] + 1;
}

/// <summary>A slot component that renders <c>&lt;p class="slot"&gt;TypeName&lt;/p&gt;</c> and counts its instances.</summary>
public abstract class SlotPart : ComponentBase
{
    [Inject]
    private SlotInstances? Instances { get; set; }

    protected override void OnInitialized() => Instances?.Created(GetType());

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "p");
        builder.AddAttribute(1, "class", "slot");
        builder.AddContent(2, Text);
        builder.CloseElement();
    }

    protected virtual string Text => GetType().Name;
}

/// <summary>A user tab base: shows its type name and the user.</summary>
public abstract class TabPart : SlotPart
{
    [Parameter]
    public AdminUserRef User { get; set; } = default!;

    protected override string Text => $"{GetType().Name} {User.UserType}/{User.UserId}";
}

public sealed class OrdersTab : TabPart;

public sealed class NotesTab : TabPart;

public sealed class CustomerOnlyTab : TabPart;

public sealed class SecretTab : TabPart;

public sealed class ThrowingTab : TabPart
{
    protected override void OnInitialized() => throw new InvalidOperationException("tab failed");
}

public sealed class SalesWidget : SlotPart;

public sealed class StockWidget : SlotPart;

public sealed class SecretWidget : SlotPart;

/// <summary>Throws in <c>OnInitialized</c>.</summary>
public sealed class ThrowingWidget : SlotPart
{
    protected override void OnInitialized() => throw new InvalidOperationException("widget failed");
}

/// <summary>Throws after an await in <c>OnInitializedAsync</c>.</summary>
public sealed class AsyncThrowingWidget : SlotPart
{
    protected override async Task OnInitializedAsync()
    {
        await Task.Yield();
        throw new InvalidOperationException("widget failed later");
    }
}

/// <summary>Throws in a click handler.</summary>
public sealed class ClickThrowingWidget : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "button");
        builder.AddAttribute(1, "class", "throw");
        builder.AddAttribute(2, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, () => throw new InvalidOperationException("click failed")));
        builder.AddContent(3, "Throw");
        builder.CloseElement();
    }
}

/// <summary>Not a valid slot: it has a route (V16).</summary>
[Route("/shop/widget")]
public sealed class RoutableWidget : SlotPart;

/// <summary>Not a valid tab: no <c>User</c> parameter (V16).</summary>
public sealed class NoUserTab : SlotPart;

/// <summary>Not a valid tab: <c>User</c> is not a parameter (V16).</summary>
public sealed class UserNotParameterTab : SlotPart
{
    public AdminUserRef User { get; set; } = default!;
}

/// <summary>Not a valid tab: <c>User</c> has the wrong type (V16).</summary>
public sealed class UserWrongTypeTab : SlotPart
{
    [Parameter]
    public string User { get; set; } = string.Empty;
}

/// <summary>Throws <see cref="AdminForbiddenException"/> with <see cref="AdminForbiddenReason.MissingPermission"/>, as a service check does.</summary>
public sealed class ForbiddenWidget : SlotPart
{
    protected override void OnInitialized() => throw new AdminForbiddenException("test.write", AdminForbiddenReason.MissingPermission);
}

/// <summary>Throws <see cref="AdminForbiddenException"/> with <see cref="AdminForbiddenReason.MfaRequired"/>.</summary>
public sealed class MfaForbiddenWidget : SlotPart
{
    protected override async Task OnInitializedAsync()
    {
        await Task.Yield();
        throw new AdminForbiddenException("test.secret", AdminForbiddenReason.MfaRequired);
    }
}

/// <summary>A tab whose service denies the data.</summary>
public sealed class ForbiddenTab : TabPart
{
    protected override void OnInitialized() => throw new AdminForbiddenException("test.write", AdminForbiddenReason.MissingPermission);
}

/// <summary>A base with a <c>User</c> parameter of another type.</summary>
public abstract class StringUserBase : SlotPart
{
    [Parameter]
    public string User { get; set; } = string.Empty;
}

/// <summary>Hides the base <c>User</c> with a valid parameter (two public properties named User).</summary>
public sealed class HidingUserTab : StringUserBase
{
    [Parameter]
    public new AdminUserRef User { get; set; } = default!;
}

/// <summary>A base with a valid <c>User</c> parameter.</summary>
public abstract class RefUserBase : SlotPart
{
    [Parameter]
    public AdminUserRef User { get; set; } = default!;
}

/// <summary>Hides a valid base <c>User</c> with a property of another type: not valid.</summary>
public sealed class HidingWrongUserTab : RefUserBase
{
    [Parameter]
    public new string User { get; set; } = string.Empty;
}

/// <summary>Inherits a valid <c>User</c> parameter.</summary>
public sealed class InheritedUserTab : RefUserBase;

/// <summary>Shows its parameter and the context that the dashboard gives it.</summary>
public sealed class ParameterWidget : ComponentBase
{
    [Parameter]
    public string? Greeting { get; set; }

    [CascadingParameter]
    public AdminWidgetContext? Context { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "p");
        builder.AddAttribute(1, "class", "param");
        builder.AddContent(2, $"{Greeting}|{Context?.Id}|{Context?.TimeZone.Id}|{string.Join(',', Context?.Parameters.Keys ?? [])}");
        builder.CloseElement();
    }
}
