using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The copy button and the console must show the same node check. One builder
/// makes that true, and this holds the block's shape.
/// </summary>
public class CheckReportTextTests
{
    [Fact]
    public async Task The_copied_block_holds_the_same_lines_as_the_check()
    {
        await using var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-report-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        string text = vm.CheckReportText();
        string[] lines = text.Split(Environment.NewLine);

        Assert.Equal("Node check", lines[0]);
        Assert.True(lines.Length >= 3, text);
        Assert.Equal(vm.CheckReportText(), text);
        Assert.Contains(lines, line => line.Length > 0 && line != "Node check");
    }
}
