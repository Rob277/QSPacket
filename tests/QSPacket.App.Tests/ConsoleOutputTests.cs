using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

public class ConsoleOutputTests
{
    [Fact]
    public async Task CopyableOutputIncludesTimestampsAndMultipleLines()
    {
        await using var vm = new MainWindowViewModel();
        vm.AppendLine(ConsoleLineKind.Info, "first diagnostic");
        vm.AppendLine(ConsoleLineKind.Warning, "second diagnostic");
        Assert.Contains("] first diagnostic", vm.OutputText);
        Assert.Contains("] second diagnostic", vm.OutputText);
        Assert.Contains(Environment.NewLine, vm.OutputText);
    }

    [Fact]
    public async Task ClearingConsoleReplacesCopyableOutput()
    {
        await using var vm = new MainWindowViewModel();
        vm.AppendLine(ConsoleLineKind.Error, "old diagnostic");
        vm.ClearConsoleCommand.Execute(null);
        Assert.DoesNotContain("old diagnostic", vm.OutputText);
        Assert.Contains("Console cleared.", vm.OutputText);
    }
}
