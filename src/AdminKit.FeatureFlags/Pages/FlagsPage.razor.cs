using System.Globalization;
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
    private IStringLocalizer? _strings;
    private string? _message;
    private string? _error;
    private string _filter = string.Empty;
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
        _message = null;
        _error = null;
        if (_needsStepUp)
        {
            // The controls show; the link to the step-up page comes when the admin uses one.
            _stepUpShown = true;
            return;
        }

        _panel = new FlagPanel(row.Declaration.Key, isReset, (row.Override ?? row.IgnoredRow)?.Version, IsOn(row.Value))
        {
        };
        ShowState(_panel, row);
    }

    private void OpenRemovedPanel(FlagRow stored)
    {
        _message = null;
        _error = null;
        if (_needsStepUp)
        {
            // The controls show; the link to the step-up page comes when the admin uses one.
            _stepUpShown = true;
            return;
        }

        _panel = new FlagPanel(stored.Key, isReset: true, stored.Version, false)
        {
        };
        ShowState(_panel, null);
    }

    // The state line of the panel: what applies now, or what applies after the reset. A null row is a key
    // that is not declared. Set again after a conflict, so the line shows the other admin's value.
    private void ShowState(FlagPanel panel, FlagListRow? row)
    {
        panel.StateValue = row is null ? L["FlagsNotSet"].Value : panel.IsReset ? AfterResetValue(row) : ValueText(row.Value);
        panel.StateSource = row is null ? L["FlagsSourceNotSet"].Value : panel.IsReset ? AfterResetSource(row) : SourceName(row.Source);
    }

    private void ClosePanel() => _panel = null;

    private static void ValueChanged(FlagPanel panel, bool value)
    {
        panel.Value = value;
        panel.Errors.Clear();
        panel.Notices.Clear();
        panel.Warnings.Clear();
        panel.Confirmed = false;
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
            var result = panel.IsReset
                ? await Flags.ResetAsync(panel.Key, panel.Version, panel.Reason, confirm, _disposed.Token)
                : await Flags.SetAsync(panel.Key, panel.Value ? "true" : "false", panel.Version, panel.Reason, confirm, _disposed.Token);
            await ApplyAsync(panel, result);
        }
        catch (AdminForbiddenException forbidden)
        {
            _panel = null;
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

    private async Task ApplyAsync(FlagPanel panel, FlagChangeResult result)
    {
        switch (result.Status)
        {
            case FlagChangeStatus.Saved:
                _panel = null;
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
                var row = _list?.Rows.FirstOrDefault(r => string.Equals(r.Declaration.Key, panel.Key, StringComparison.OrdinalIgnoreCase));
                panel.Version = (row?.Override ?? row?.IgnoredRow)?.Version
                    ?? _list?.NotDeclared.FirstOrDefault(n => n.Row.Key == panel.Key).Row?.Version;
                ShowState(panel, row);
                panel.Warnings.Clear();
                panel.Notices.Add(L["FlagsConflict"].Value);
                break;
            case FlagChangeStatus.NotFound:
                _panel = null;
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

    private string ValueText(string? value) =>
        bool.TryParse(value, out var on) ? L[on ? "FlagsOn" : "FlagsOff"].Value : value ?? L["FlagsNotSet"].Value;

    private string SourceName(FlagSource source) => source switch
    {
        FlagSource.Override => L["FlagsSourceOverride"].Value,
        FlagSource.Configuration => L["FlagsSourceConfiguration"].Value,
        FlagSource.CodeDefault => L["FlagsSourceCodeDefault"].Value,
        _ => L["FlagsSourceNotSet"].Value,
    };

    // What the key shows once the override is gone: the configuration value, else the code default.
    private string AfterResetValue(FlagListRow row) => ValueText(row.ConfigurationValue ?? row.Declaration.Default);

    private string AfterResetSource(FlagListRow row) =>
        SourceName(row.ConfigurationValue is not null ? FlagSource.Configuration : row.Declaration.Default is not null ? FlagSource.CodeDefault : FlagSource.NotSet);

    private string LowerText(FlagListRow row) =>
        row.ConfigurationValue is { } lower ? L["FlagsConfigurationValue", ValueText(lower)].Value
        : row.Declaration.Default is { } code ? L["FlagsCodeDefaultValue", ValueText(code)].Value
        : L["FlagsNotSet"].Value;

    private string SourceText(FlagListRow row) => row.Ignored switch
    {
        FlagIgnoreCause.TypeChanged => L["FlagsIgnoredTypeChanged"].Value,
        FlagIgnoreCause.ValueNotValid => L["FlagsIgnoredValueNotValid"].Value,
        _ => SourceName(row.Source),
    };

    private static string SourceClass(FlagListRow row) =>
        row.Ignored is not null ? "adminkit-flags-source-ignored" : "adminkit-flags-source-" + row.Source.ToString().ToLowerInvariant();

    private string ChangedText(FlagListRow row) =>
        row.Override is { } stored ? L["FlagsChangedBy", stored.UpdatedBy, FormatTime(stored.UpdatedAt)].Value
        : row.IgnoredRow is { } ignored ? L["FlagsChangedBy", ignored.UpdatedBy, FormatTime(ignored.UpdatedAt)].Value
        : L["FlagsNever"].Value;

    private static string FormatTime(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private string PanelTitle(FlagPanel panel) => L[panel.IsReset ? "FlagsResetTitle" : "FlagsEditTitle", panel.Key].Value;

    private string PanelState(FlagPanel panel) => L[panel.IsReset ? "FlagsAfterReset" : "FlagsAppliesNow", panel.StateValue, panel.StateSource].Value;

    private string StepUpHref() => "step-up?ReturnUrl=" + Uri.EscapeDataString(new Uri(Navigation.Uri).PathAndQuery);

    [LoggerMessage(EventId = 50, Level = LogLevel.Warning, Message = "AdminKit feature flags: the page cannot load the list ({Exception}).")]
    private static partial void LogLoadFailed(ILogger logger, string exception);

    [LoggerMessage(EventId = 51, Level = LogLevel.Warning, Message = "AdminKit feature flags: a change failed on the page ({Exception}).")]
    private static partial void LogSaveFailed(ILogger logger, string exception);

    private sealed record FlagGroup(string Name, IReadOnlyList<FlagListRow> Rows);

    private sealed class FlagPanel(string key, bool isReset, int? version, bool value)
    {
        public string Key { get; } = key;

        public bool IsReset { get; } = isReset;

        public int? Version { get; set; } = version;

        public bool Value { get; set; } = value;

        public string Reason { get; set; } = string.Empty;

        public string StateValue { get; set; } = string.Empty;

        public string StateSource { get; set; } = string.Empty;

        public List<string> Errors { get; } = [];

        public List<string> Notices { get; } = [];

        public List<string> Warnings { get; } = [];

        public bool Confirmed { get; set; }

        public bool Saving { get; set; }

    }
}
