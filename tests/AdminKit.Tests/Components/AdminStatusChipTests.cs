using AdminKit.Components;
using AdminKit.Tests.Shell;

namespace AdminKit.Tests.Components;

public sealed class AdminStatusChipTests : ShellTestContext
{
    [Theory]
    [InlineData(AdminStatusTone.Neutral, "neutral")]
    [InlineData(AdminStatusTone.Success, "success")]
    [InlineData(AdminStatusTone.Warning, "warning")]
    [InlineData(AdminStatusTone.Error, "error")]
    public void The_chip_is_a_soft_filled_chip_with_the_class_of_its_tone(AdminStatusTone tone, string name)
    {
        var chip = Render<AdminStatusChip>(p => p.Add(x => x.Text, "Paid").Add(x => x.Tone, tone)).Find(".adminkit-status-chip");

        Assert.Contains("mud-chip-filled", chip.ClassList);
        Assert.Contains("adminkit-status-" + name, chip.ClassList);
        Assert.Contains("Paid", chip.TextContent, StringComparison.Ordinal);
    }
}
