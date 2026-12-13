using AdminKit.Components;
using AdminKit.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using MudBlazor;

namespace AdminKit.Tests.Components;

public sealed class AdminToastTests : ShellTestContext
{
    private AdminToast Toast => new(Services.GetRequiredService<ISnackbar>(), Services.GetRequiredService<IStringLocalizer<AdminKitStrings>>());

    private ISnackbar Snackbar => Services.GetRequiredService<ISnackbar>();

    [Fact]
    public void Each_kind_shows_its_severity()
    {
        var toast = Toast;

        toast.Success("a");
        toast.Info("b");
        toast.Warning("c");
        toast.Error("d");

        Assert.Equal([Severity.Success, Severity.Info, Severity.Warning, Severity.Error], Snackbar.ShownSnackbars.Select(s => s.Severity));
    }

    [Fact]
    public void The_same_text_shows_once()
    {
        var toast = Toast;

        toast.Success("Saved");
        toast.Success("Saved");
        toast.Info("Saved");

        Assert.Equal(2, Snackbar.ShownSnackbars.Count());
    }

    [Fact]
    public void An_error_can_carry_a_reference()
    {
        Toast.Error("Failed", "abc123");

        Assert.Contains("Reference: abc123", Snackbar.ShownSnackbars.Single().Message?.ToString(), StringComparison.Ordinal);
    }
}
