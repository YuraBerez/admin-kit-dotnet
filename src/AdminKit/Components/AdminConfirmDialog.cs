using Microsoft.Extensions.Localization;
using MudBlazor;

namespace AdminKit.Components;

/// <summary>
/// A confirm dialog that a module opens from code and awaits. A host module gets the service from the
/// container. One look for every confirm in the admin (ADR-0015).
/// </summary>
public sealed class AdminConfirmDialog
{
    private readonly IDialogService _dialogs;
    private readonly IStringLocalizer<AdminKitStrings> _localizer;

    internal AdminConfirmDialog(IDialogService dialogs, IStringLocalizer<AdminKitStrings> localizer)
    {
        _dialogs = dialogs;
        _localizer = localizer;
    }

    /// <summary>Shows the dialog and waits for the answer.</summary>
    /// <param name="title">The title.</param>
    /// <param name="message">The question.</param>
    /// <param name="confirmText">The text of the confirm button.</param>
    /// <param name="destructive">True for an action that deletes or cannot be undone: the confirm button gets the danger look.</param>
    /// <param name="cancelText">The text of the cancel button. Without a value, "Cancel".</param>
    /// <param name="ct">Cancels the wait and closes the dialog.</param>
    /// <returns>True when the admin confirms. False for cancel, the close icon, Escape or a click outside.</returns>
    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive = false, string? cancelText = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(confirmText);
        var parameters = new DialogParameters<AdminConfirmDialogContent>
        {
            { x => x.Message, message },
            { x => x.ConfirmText, confirmText },
            { x => x.CancelText, cancelText ?? _localizer["Cancel"].Value },
            { x => x.Destructive, destructive },
        };
        var reference = await _dialogs.ShowAsync<AdminConfirmDialogContent>(title, parameters, new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseOnEscapeKey = true });
        // A circuit has a synchronization context: close the dialog on it, not on the thread of the token.
        var context = SynchronizationContext.Current;
        await using var registration = ct.Register(() =>
        {
            if (context is null)
            {
                reference.Close();
            }
            else
            {
                context.Post(_ => reference.Close(), null);
            }
        });
        var result = await reference.Result;
        ct.ThrowIfCancellationRequested();
        return result is { Canceled: false, Data: true };
    }
}
