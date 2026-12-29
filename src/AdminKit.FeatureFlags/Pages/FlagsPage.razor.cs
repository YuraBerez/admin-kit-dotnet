using AdminKit.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace AdminKit.FeatureFlags.Pages;

/// <summary>The code of the feature flags page. Not a contract (the router needs a public type).</summary>
public sealed partial class FlagsPage : IDisposable
{
    private const string GuideUrl = "https://github.com/YuraBerez/admin-kit-dotnet/blob/main/docs/feature-flags.md";

    private readonly CancellationTokenSource _disposed = new();
    private FlagsList? _list;
    private FlagPanel? _panel;
    private FlagPanelContext? _panelContext;
    private IStringLocalizer? _strings;
    private string? _message;
    private string? _error;
    private string _filter = string.Empty;
    private int _version;
    private bool _loading = true;
    private bool _loadFailed;
    private bool _canManage;
    private bool _needsStepUp;
    private bool _stepUpShown;

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed.Cancel();
        _disposed.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task OnInitializedAsync()
    {
        _strings = Settings.StringsType is { } type ? LocalizerFactory.Create(type) : null;
        try
        {
            // The exception tells a role that has the permission but no MFA session (the controls show
            // and the step-up link opens on use) from a role that does not have it (no control).
            await Access.EnsurePermissionAsync(FlagsPermissions.Manage, _disposed.Token);
            _canManage = true;
        }
        catch (AdminForbiddenException forbidden) when (forbidden.Reason == AdminForbiddenReason.MfaRequired)
        {
            _canManage = true;
            _needsStepUp = true;
        }
        catch (AdminForbiddenException)
        {
            _canManage = false;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _loadFailed = false;
        try
        {
            _list = await Flags.ListAsync(_disposed.Token);
            _version++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not AdminForbiddenException and not OutOfMemoryException)
        {
            LogLoadFailed(Logger, ex.GetType().Name);
            _loadFailed = true;
        }

        _loading = false;
    }

    private void OpenPanel(FlagListRow row, bool isReset)
    {
        if (!BeginPanel())
        {
            return;
        }

        Show(new FlagPanel(isReset ? FlagPanelKind.Reset : FlagPanelKind.Set, row.Declaration.Key, (row.Override ?? row.IgnoredRow)?.Version)
        {
            Declaration = row.Declaration,
            Type = row.Declaration.Type,
            BoolValue = IsOn(row.Value),
            Text = row.Value ?? row.Declaration.Default ?? string.Empty,
        });
        ShowState(_panel!, row);
    }

    private void OpenRemovedPanel(FlagRow stored)
    {
        if (!BeginPanel())
        {
            return;
        }

        Show(new FlagPanel(FlagPanelKind.Reset, stored.Key, stored.Version));
        ShowState(_panel!, null);
    }

    // The controls show for an admin with no MFA session; the link to the step-up page comes when the
    // admin uses one.
    private bool BeginPanel()
    {
        _message = null;
        _error = null;
        if (_needsStepUp)
        {
            _stepUpShown = true;
            return false;
        }

        return true;
    }

    private void Show(FlagPanel panel)
    {
        _panel = panel;
        _panelContext = new FlagPanelContext(
            panel,
            EventCallback.Factory.Create(this, SaveAsync),
            EventCallback.Factory.Create(this, ClosePanel),
            EventCallback.Factory.Create(this, CheckNameAsync),
            EventCallback.Factory.Create(this, () => { }),
            Settings.Dynamic?.Prefix);
    }

    // The state line of the panel: what applies now, or what applies after the reset. A null row is a key
    // that is not declared. Set again after a conflict, so the line shows the other admin's value.
    private void ShowState(FlagPanel panel, FlagListRow? row)
    {
        panel.StateValue = row is null ? L["FlagsNotSet"].Value : panel.Kind == FlagPanelKind.Reset ? AfterResetValue(row) : ValueText(row.Value, row.Declaration.Type);
        panel.StateSource = row is null ? L["FlagsSourceNotSet"].Value : panel.Kind == FlagPanelKind.Reset ? AfterResetSource(row) : SourceName(row.Source);
    }

    private void ClosePanel()
    {
        _panel = null;
        _panelContext = null;
    }

    private static bool CannotSave(FlagPanel panel) =>
        panel.Saving || string.IsNullOrWhiteSpace(panel.Reason) || panel.Errors.Count > 0 || (panel.Warnings.Count > 0 && !panel.Confirmed);

    private async Task SaveAsync()
    {
        if (_panel is not { } panel || CannotSave(panel))
        {
            return;
        }

        panel.Saving = true;
        panel.Errors.Clear();
        panel.Notices.Clear();
        var confirm = panel.Warnings.Count > 0 && panel.Confirmed;
        try
        {
            await ApplyAsync(panel, await SendAsync(panel, confirm));
        }
        catch (AdminForbiddenException forbidden)
        {
            ClosePanel();
            _needsStepUp = forbidden.Reason == AdminForbiddenReason.MfaRequired;
            _stepUpShown = _needsStepUp;
            _error = _needsStepUp ? null : L["FlagsForbidden"].Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            LogSaveFailed(Logger, ex.GetType().Name);
            panel.Notices.Add(L["FlagsSaveFailed"].Value);
        }
        finally
        {
            panel.Saving = false;
        }
    }

    private async Task<FlagChangeResult> SendAsync(FlagPanel panel, bool confirm)
    {
        var token = _disposed.Token;
        switch (panel.Kind)
        {
            case FlagPanelKind.Reset:
                return await Flags.ResetAsync(panel.Key, panel.Version, panel.Reason, confirm, token);
            case FlagPanelKind.Create:
                panel.TryBuildSchema(out var created);
                return await Dynamic.CreateAsync(panel.Name.Trim(), created, panel.ValueForService, panel.Reason, confirm, token);
            case FlagPanelKind.Schema:
                panel.TryBuildSchema(out var schema);
                return await Dynamic.EditSchemaAsync(panel.Key, schema, panel.Version, panel.Reason, token);
            case FlagPanelKind.Delete:
                return await Dynamic.DeleteAsync(panel.Key, panel.Version, panel.Reason, confirm, token);
            default:
                return await Flags.SetAsync(panel.Key, panel.ValueForService, panel.Version, panel.Reason, confirm, token);
        }
    }

    private async Task ApplyAsync(FlagPanel panel, FlagChangeResult result)
    {
        switch (result.Status)
        {
            case FlagChangeStatus.Saved:
                ClosePanel();
                _message = L["FlagsSaved", (int)(Settings.ReloadInterval + Settings.ReadBudget).TotalSeconds].Value;
                await LoadAsync();
                break;
            case FlagChangeStatus.NeedsConfirmation:
                panel.Warnings.Clear();
                panel.Warnings.AddRange(result.Messages);
                panel.Confirmed = false;
                break;
            case FlagChangeStatus.Conflict:
                // The row is loaded again; the typed value and reason stay in the panel.
                await LoadAsync();
                ShowAfterConflict(panel);
                panel.Warnings.Clear();
                panel.Notices.Add(L["FlagsConflict"].Value);
                break;
            case FlagChangeStatus.NotFound:
                ClosePanel();
                _error = L["FlagsNotFound"].Value;
                await LoadAsync();
                break;
            case FlagChangeStatus.Refused:
                // A rule error blocks Save until the admin changes the value.
                panel.Warnings.Clear();
                panel.Errors.AddRange(result.Messages.Select(IssueText));
                break;
            default:
                panel.Warnings.Clear();
                panel.Notices.AddRange(result.Messages.Select(IssueText));
                break;
        }
    }

    private void ShowAfterConflict(FlagPanel panel)
    {
        var row = _list?.Rows.FirstOrDefault(r => string.Equals(r.Declaration.Key, panel.Key, StringComparison.OrdinalIgnoreCase));
        var dynamicRow = _list?.Dynamic?.Rows.FirstOrDefault(r => string.Equals(r.Row.Key, panel.Key, StringComparison.OrdinalIgnoreCase));
        panel.Version = (row?.Override ?? row?.IgnoredRow)?.Version
            ?? dynamicRow?.Row.Version
            ?? _list?.NotDeclared.FirstOrDefault(n => n.Row.Key == panel.Key).Row?.Version;
        if (dynamicRow is not null)
        {
            panel.StateValue = ValueText(dynamicRow.Row.Value, FlagValues.FromStoredName(dynamicRow.Row.ValueType) ?? FlagValueType.String);
            panel.StateSource = SourceName(FlagSource.Override);
            panel.CurrentValue = dynamicRow.Row.Value;
        }
        else if (panel.Kind is FlagPanelKind.Set or FlagPanelKind.Reset)
        {
            ShowState(panel, row);
        }
    }

    private IEnumerable<FlagGroup> Groups(FlagsList list)
    {
        var filter = _filter?.Trim() ?? string.Empty;
        var rows = list.Rows.Where(r => filter.Length == 0
            || r.Declaration.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || Resolve(r.Declaration.Description).Contains(filter, StringComparison.OrdinalIgnoreCase));
        return rows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Declaration.Group) ? null : Resolve(r.Declaration.Group))
            .OrderBy(g => g.Key is null ? 1 : 0)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new FlagGroup(g.Key ?? L["FlagsOther"].Value, [.. g.OrderBy(r => r.Declaration.Key, StringComparer.OrdinalIgnoreCase)]));
    }

    private string Resolve(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (_strings is null)
        {
            return text;
        }

        var localized = _strings[text];
        return localized.ResourceNotFound ? text : localized.Value;
    }

    private string IssueText(FlagIssue issue) => IssueText(issue.Message);

    private string IssueText(string message) =>
        string.Equals(message, FlagRuleRunner.RuleFailed, StringComparison.Ordinal) ? L["FlagsRuleFailed"].Value : message;

    private static bool IsOn(string? value) => bool.TryParse(value, out var on) && on;

    private string ValueText(string? value, FlagValueType type) =>
        value is null ? L["FlagsNotSet"].Value : FlagFormat.Short(value, FlagValues.StoredName(type), L["FlagsOn"].Value, L["FlagsOff"].Value, L["FlagsValueEmpty"].Value);

    private string TypeName(FlagValueType type) => type switch
    {
        FlagValueType.Bool => L["FlagsTypeBool"].Value,
        FlagValueType.String => L["FlagsTypeString"].Value,
        FlagValueType.Integer => L["FlagsTypeInteger"].Value,
        FlagValueType.Number => L["FlagsTypeNumber"].Value,
        _ => L["FlagsTypeJson"].Value,
    };

    private string SourceName(FlagSource source) => source switch
    {
        FlagSource.Override => L["FlagsSourceOverride"].Value,
        FlagSource.Configuration => L["FlagsSourceConfiguration"].Value,
        FlagSource.CodeDefault => L["FlagsSourceCodeDefault"].Value,
        _ => L["FlagsSourceNotSet"].Value,
    };

    // What the key shows once the override is gone: the configuration value, else the code default.
    private string AfterResetValue(FlagListRow row) => ValueText(row.ConfigurationValue ?? row.Declaration.Default, row.Declaration.Type);

    private string AfterResetSource(FlagListRow row) =>
        SourceName(row.ConfigurationValue is not null ? FlagSource.Configuration : row.Declaration.Default is not null ? FlagSource.CodeDefault : FlagSource.NotSet);

    private string LowerText(FlagListRow row) =>
        row.ConfigurationValue is { } lower ? L["FlagsConfigurationValue", ValueText(lower, row.Declaration.Type)].Value
        : row.Declaration.Default is { } code ? L["FlagsCodeDefaultValue", ValueText(code, row.Declaration.Type)].Value
        : L["FlagsNotSet"].Value;

    private string SourceText(FlagListRow row) => row.Ignored switch
    {
        FlagIgnoreCause.TypeChanged => L["FlagsIgnoredTypeChanged"].Value,
        FlagIgnoreCause.ValueNotValid => L["FlagsIgnoredValueNotValid"].Value,
        _ => SourceName(row.Source),
    };

    private static string SourceClass(FlagListRow row) =>
        row.Ignored is not null ? "adminkit-flags-source-ignored" : "adminkit-flags-source-" + row.Source.ToString().ToLowerInvariant();

    private static AdminStatusTone SourceTone(FlagListRow row) => row.Ignored is not null ? AdminStatusTone.Warning : AdminStatusTone.Neutral;

    private static Task<AdminDataPage<T>> Rows<T>(IReadOnlyList<T> rows) =>
        Task.FromResult(new AdminDataPage<T> { Items = rows, TotalCount = rows.Count });

    private static IReadOnlyList<FlagRow> RemovedRows(FlagsList list) => [.. list.NotDeclared.Select(n => n.Row)];

    private string ChangedText(FlagListRow row) =>
        row.Override is { } stored ? L["FlagsChangedBy", stored.UpdatedBy, FormatTime(stored.UpdatedAt)].Value
        : row.IgnoredRow is { } ignored ? L["FlagsChangedBy", ignored.UpdatedBy, FormatTime(ignored.UpdatedAt)].Value
        : L["FlagsNever"].Value;

    private static string FormatTime(DateTimeOffset time) => FlagFormat.Time(time);

    private string StepUpHref() => "step-up?ReturnUrl=" + Uri.EscapeDataString(new Uri(Navigation.Uri).PathAndQuery);

    [LoggerMessage(EventId = 50, Level = LogLevel.Warning, Message = "AdminKit feature flags: the page cannot load the list ({Exception}).")]
    private static partial void LogLoadFailed(ILogger logger, string exception);

    [LoggerMessage(EventId = 51, Level = LogLevel.Warning, Message = "AdminKit feature flags: a change failed on the page ({Exception}).")]
    private static partial void LogSaveFailed(ILogger logger, string exception);

    private sealed record FlagGroup(string Name, IReadOnlyList<FlagListRow> Rows);
}
