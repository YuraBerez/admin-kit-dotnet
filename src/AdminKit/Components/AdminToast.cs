using MudBlazor;

namespace AdminKit.Components;

/// <summary>
/// Short messages that show in a corner of the admin and go away. A host module gets the service from
/// the container. The same text shows once at a time. An error stays until the admin closes it.
/// </summary>
public sealed class AdminToast
{
    private readonly ISnackbar _snackbar;
    private readonly Microsoft.Extensions.Localization.IStringLocalizer<AdminKitStrings> _localizer;

    internal AdminToast(ISnackbar snackbar, Microsoft.Extensions.Localization.IStringLocalizer<AdminKitStrings> localizer)
    {
        _snackbar = snackbar;
        _localizer = localizer;
    }

    /// <summary>Shows a success message.</summary>
    /// <param name="message">The text.</param>
    public void Success(string message) => Show(message, Severity.Success, persistent: false);

    /// <summary>Shows an information message.</summary>
    /// <param name="message">The text.</param>
    public void Info(string message) => Show(message, Severity.Info, persistent: false);

    /// <summary>Shows a warning.</summary>
    /// <param name="message">The text.</param>
    public void Warning(string message) => Show(message, Severity.Warning, persistent: false);

    /// <summary>Shows an error that stays until the admin closes it.</summary>
    /// <param name="message">The text. Do not pass exception text.</param>
    /// <param name="reference">An optional reference ID that the admin can quote to support.</param>
    public void Error(string message, string? reference = null) =>
        Show(string.IsNullOrEmpty(reference) ? message : message + " " + _localizer["StateReference", reference], Severity.Error, persistent: true);

    private void Show(string message, Severity severity, bool persistent)
    {
        ArgumentNullException.ThrowIfNull(message);
        _snackbar.Add(message, severity, options =>
        {
            options.RequireInteraction = persistent;
            options.ShowCloseIcon = true;
        }, key: severity + ":" + message);
    }
}
