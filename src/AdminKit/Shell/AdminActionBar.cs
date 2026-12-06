using AdminKit.Modules;
using AdminKit.Roles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.Localization;
using MudBlazor;

namespace AdminKit.Shell;

/// <summary>
/// The buttons of the actions (<see cref="IAdminModuleBuilder.AddAction{TTarget}"/>) for app users
/// (<see cref="AdminUserRef"/>) or entity rows (<see cref="AdminEntityRef"/>). The user and entity
/// pages place it: on a row or a detail page with one target, on the list with the selection
/// (<see cref="Bulk"/>). It shows the actions of the scope and the target type that fit every
/// target (user type, entity key, deleted rows or not) and whose permission the admin has, in catalog order; it filters again after a committed
/// role change. A click asks for the confirmation and the reason when the action needs them, then
/// calls <see cref="AdminActionRunner"/>, which checks everything again. The result shows under the
/// buttons. A denial shows the access text, with a link to the step-up page for
/// <see cref="AdminForbiddenReason.MfaRequired"/> (a link, not a redirect, as in a module slot).
/// The checks here are a convenience only. Not a contract.
/// </summary>
/// <typeparam name="TTarget">The target type.</typeparam>
internal sealed class AdminActionBar<TTarget> : ComponentBase, IDisposable
    where TTarget : notnull
{
    private List<AdminActionEntry> _actions = [];
    private AdminActionEntry? _pending;
    private string? _reason;
    private bool _busy;
    private Severity _severity;
    private List<string> _messages = [];
    private bool _stepUp;
    private CancellationTokenSource? _run;

    /// <summary>The targets: one for a row, the selection for <see cref="Bulk"/>.</summary>
    [Parameter]
    [EditorRequired]
    public IReadOnlyList<TTarget> Targets { get; set; } = [];

    /// <summary>True for the bulk actions of a selection; false for the row actions of one target.</summary>
    [Parameter]
    public bool Bulk { get; set; }

    /// <summary>True for deleted entity rows: only the actions for deleted rows (restore) show. False shows the other actions.</summary>
    [Parameter]
    public bool Deleted { get; set; }

    /// <summary>Called after every run, for example to load the list again.</summary>
    [Parameter]
    public EventCallback OnCompleted { get; set; }

    [Inject]
    private AdminModuleCatalog Catalog { get; set; } = default!;

    [Inject]
    private IAdminAuthorization Access { get; set; } = default!;

    [Inject]
    private AdminActionRunner Runner { get; set; } = default!;

    [Inject]
    private AdminModuleStrings ModuleText { get; set; } = default!;

    [Inject]
    private AdminPermissionsChanged Changes { get; set; } = default!;

    [Inject]
    private IStringLocalizer<AdminKitStrings> L { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    /// <summary>
    /// Stops the filter after role changes, and cancels a running action: a closed circuit stops a
    /// bulk run after the current target. The run disposes its own token source when it ends.
    /// </summary>
    public void Dispose()
    {
        Changes.Changed -= OnPermissionsChanged;
        _run?.Cancel();
    }

    /// <inheritdoc />
    protected override void OnInitialized() => Changes.Changed += OnPermissionsChanged;

    /// <inheritdoc />
    protected override Task OnParametersSetAsync()
    {
        ArgumentNullException.ThrowIfNull(Targets);
        return FilterAsync();
    }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (_actions.Count == 0 && _messages.Count == 0)
        {
            return;
        }

        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "class", "adminkit-actions");
        foreach (var action in _actions)
        {
            builder.OpenComponent<MudButton>(2);
            builder.SetKey(action);
            builder.AddComponentParameter(3, nameof(MudButton.Variant), Variant.Outlined);
            builder.AddComponentParameter(4, nameof(MudButton.Class), "adminkit-action mr-2");
            builder.AddComponentParameter(5, nameof(MudButton.Disabled), _busy || Targets.Count == 0);
            builder.AddComponentParameter(6, nameof(MudButton.OnClick), EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, () => StartAsync(action)));
            builder.AddMultipleAttributes(7, [new("data-adminkit-action", action.Action.Id)]);
            builder.AddComponentParameter(8, nameof(MudButton.ChildContent), (RenderFragment)(b => b.AddContent(0, Title(action))));
            builder.CloseComponent();
        }

        if (_pending is { } pending)
        {
            builder.OpenElement(10, "div");
            builder.AddAttribute(11, "class", "adminkit-action-confirm mt-2");
            builder.OpenComponent<MudText>(12);
            builder.AddComponentParameter(13, nameof(MudText.ChildContent), (RenderFragment)(b => b.AddContent(0, Bulk
                ? L["ActionConfirmBulk", Title(pending), Targets.Count].Value
                : L["ActionConfirm", Title(pending)].Value)));
            builder.CloseComponent();
            if (pending.Action.RequiresReason)
            {
                builder.OpenComponent<MudTextField<string>>(14);
                builder.AddComponentParameter(15, nameof(MudTextField<string>.Label), L["ActionReason"].Value);
                builder.AddComponentParameter(34, nameof(MudTextField<string>.Variant), Variant.Outlined);
                builder.AddComponentParameter(35, nameof(MudTextField<string>.Margin), Margin.Dense);
                builder.AddComponentParameter(16, nameof(MudTextField<string>.Class), "adminkit-action-reason");
                builder.AddComponentParameter(17, nameof(MudTextField<string>.MaxLength), AdminActionRunner.MaxReasonLength);
                builder.AddComponentParameter(18, nameof(MudTextField<string>.Immediate), true);
                builder.AddComponentParameter(19, nameof(MudTextField<string>.Value), _reason);
                builder.AddComponentParameter(20, nameof(MudTextField<string>.ValueChanged), EventCallback.Factory.Create<string>(this, v => _reason = v));
                builder.CloseComponent();
            }

            builder.OpenComponent<MudButton>(21);
            builder.AddComponentParameter(22, nameof(MudButton.Variant), Variant.Filled);
            builder.AddComponentParameter(23, nameof(MudButton.Color), Color.Primary);
            builder.AddComponentParameter(24, nameof(MudButton.Class), "adminkit-action-run mr-2 mt-2");
            builder.AddComponentParameter(25, nameof(MudButton.Disabled), _busy || (pending.Action.RequiresReason && string.IsNullOrWhiteSpace(_reason)));
            builder.AddComponentParameter(26, nameof(MudButton.OnClick), EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, () => RunAsync(pending)));
            builder.AddComponentParameter(27, nameof(MudButton.ChildContent), (RenderFragment)(b => b.AddContent(0, L["ActionRun"].Value)));
            builder.CloseComponent();
            builder.OpenComponent<MudButton>(28);
            builder.AddComponentParameter(29, nameof(MudButton.Variant), Variant.Outlined);
            builder.AddComponentParameter(30, nameof(MudButton.Class), "adminkit-action-cancel mt-2");
            builder.AddComponentParameter(31, nameof(MudButton.Disabled), _busy);
            builder.AddComponentParameter(32, nameof(MudButton.OnClick), EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, Cancel));
            builder.AddComponentParameter(33, nameof(MudButton.ChildContent), (RenderFragment)(b => b.AddContent(0, L["Cancel"].Value)));
            builder.CloseComponent();
            builder.CloseElement();
        }

        if (_messages.Count > 0)
        {
            builder.OpenComponent<MudAlert>(40);
            builder.AddComponentParameter(41, nameof(MudAlert.Severity), _severity);
            builder.AddComponentParameter(42, nameof(MudAlert.Class), "adminkit-action-result mt-2");
            builder.AddComponentParameter(43, nameof(MudAlert.ChildContent), (RenderFragment)(b =>
            {
                foreach (var message in _messages)
                {
                    b.OpenElement(0, "div");
                    b.AddAttribute(1, "class", "adminkit-action-message");
                    b.AddContent(2, message);
                    b.CloseElement();
                }
            }));
            builder.CloseComponent();
        }

        if (_stepUp)
        {
            // A link, not a redirect, as in a module slot: the admin stays on the page.
            builder.OpenComponent<MudButton>(44);
            builder.AddComponentParameter(45, nameof(MudButton.Href), "step-up?ReturnUrl=" + Uri.EscapeDataString(new Uri(Navigation.Uri).PathAndQuery));
            builder.AddComponentParameter(46, nameof(MudButton.Variant), Variant.Outlined);
            builder.AddComponentParameter(47, nameof(MudButton.Class), "adminkit-forbidden-step-up mt-2");
            builder.AddComponentParameter(48, nameof(MudButton.ChildContent), (RenderFragment)(b => b.AddContent(0, L["StepUpTitle"].Value)));
            builder.CloseComponent();
        }

        builder.CloseElement();
    }

    private string Title(AdminActionEntry action) => ModuleText.Text(action.Action.Title, action.Module.Strings);

    private Task StartAsync(AdminActionEntry action)
    {
        _messages = [];
        _stepUp = false;
        if (action.Action.RequiresConfirmation || action.Action.RequiresReason)
        {
            _pending = action;
            _reason = null;
            return Task.CompletedTask;
        }

        return RunAsync(action);
    }

    private void Cancel()
    {
        _pending = null;
        _reason = null;
    }

    private async Task RunAsync(AdminActionEntry action)
    {
        _busy = true;
        _run?.Cancel();
        using var run = new CancellationTokenSource();
        _run = run;
        try
        {
            if (Bulk)
            {
                Show(action, await Runner.RunBulkAsync(action.Action.Id, Targets, _reason, run.Token));
            }
            else
            {
                Show(action, await Runner.RunAsync(action.Action.Id, Targets[0], _reason, run.Token));
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            // The bar is gone (closed circuit or page): nobody sees a result.
            return;
        }
        finally
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;
            }

            _busy = false;
            _pending = null;
            _reason = null;
        }

        if (run.IsCancellationRequested)
        {
            return;
        }

        await OnCompleted.InvokeAsync();
    }

    private void Show(AdminActionEntry action, AdminActionRun run)
    {
        _severity = run.Status switch
        {
            AdminActionStatus.Succeeded => Severity.Success,
            AdminActionStatus.Refused or AdminActionStatus.Forbidden => Severity.Warning,
            _ => Severity.Error,
        };
        _messages = [Text(action, run)];
        _stepUp = run.Forbidden == AdminForbiddenReason.MfaRequired;
    }

    private void Show(AdminActionEntry action, AdminActionBulkRun bulk)
    {
        if (bulk.Refusal != AdminActionRefusal.None)
        {
            _severity = Severity.Warning;
            _messages = [Refusal(bulk.Refusal)];
            return;
        }

        var succeeded = bulk.Count(AdminActionStatus.Succeeded);
        var failed = bulk.Count(AdminActionStatus.Failed) + bulk.Count(AdminActionStatus.Error);
        var refused = bulk.Count(AdminActionStatus.Refused) + bulk.Count(AdminActionStatus.Forbidden);
        _severity = failed + refused == 0 ? Severity.Success : succeeded == 0 ? Severity.Error : Severity.Warning;
        _messages = [L["ActionBulkSummary", succeeded, failed, refused].Value];

        // The first distinct texts of the targets that did not succeed.
        _messages.AddRange(bulk.Runs.Where(r => r.Status != AdminActionStatus.Succeeded).Select(r => Text(action, r)).Distinct(StringComparer.Ordinal).Take(3));
        _stepUp = bulk.Forbidden == AdminForbiddenReason.MfaRequired;
    }

    private string Text(AdminActionEntry action, AdminActionRun run) => run.Status switch
    {
        AdminActionStatus.Succeeded => run.Message is null ? L["ActionSucceeded"].Value : ModuleText.Text(run.Message, action.Module.Strings),
        AdminActionStatus.Failed => run.Message is null ? L["ActionError"].Value : ModuleText.Text(run.Message, action.Module.Strings),
        AdminActionStatus.Refused => Refusal(run.Refusal),
        AdminActionStatus.Forbidden => L[run.Forbidden == AdminForbiddenReason.MfaRequired ? "AccessDeniedMfa" : "ForbiddenAction"].Value,
        _ => L["ActionError"].Value,
    };

    private string Refusal(AdminActionRefusal refusal) => refusal switch
    {
        AdminActionRefusal.BulkLimit => L["ActionRefusedBulkLimit", AdminActionRunner.MaxBulkTargets].Value,
        AdminActionRefusal.Reason => L["ActionRefusedReason", AdminActionRunner.MaxReasonLength].Value,
        AdminActionRefusal.Target => L["ActionRefusedTarget"].Value,
        _ => L["ActionRefusedScope"].Value,
    };

    private async Task FilterAsync()
    {
        var visible = new List<AdminActionEntry>();
        var scope = Bulk ? AdminActionScope.Bulk : AdminActionScope.Row;
        if (Bulk || Targets.Count == 1)
        {
            foreach (var action in Catalog.Actions)
            {
                if (action.Action.Scope.HasFlag(scope)
                    && action.Action.TargetType == typeof(TTarget)
                    && action.Action.OnDeletedRows == Deleted
                    && Targets.All(t => action.Fits(t))
                    && await Access.HasPermissionAsync(action.Action.Permission))
                {
                    visible.Add(action);
                }
            }
        }

        _actions = visible;
        if (_pending is not null && !visible.Contains(_pending))
        {
            Cancel();
        }
    }

    private void OnPermissionsChanged(object? sender, AdminRoleEvent change) => _ = InvokeAsync(async () =>
    {
        await FilterAsync();
        StateHasChanged();
    });
}
