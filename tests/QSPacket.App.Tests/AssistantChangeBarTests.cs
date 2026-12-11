using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A rule's proposed change goes into the same bar and the same Enter as a
/// command the assistant proposed. The rule only suggests; the write happens
/// after the confirm, and only for the one value it names.
/// </summary>
public class AssistantChangeBarTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "qspacket-suggest-" + Guid.NewGuid().ToString("N"));

    private MainWindowViewModel _main = null!;

    private string ConfigPath => Path.Combine(_dir, "qspacket.cfg");

    private static AssistantSuggestion Suggestion(int portNum = 1, string newValue = "300") =>
        new("port-txdelay-1",
            "Port vhf has TXDELAY 0.",
            AssistantAction.ProposeChange,
            portNum,
            "TXDELAY",
            "0",
            newValue);

    public Task InitializeAsync()
    {
        _main = new MainWindowViewModel { ConfigPath = ConfigPath };
        _main.Config.Ports.Add(new PortConfig { PortNum = 1, Id = "vhf", Type = "KISS", TxDelay = 0 });

        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _main.DisposeAsync();

    [Fact]
    public void A_proposal_names_the_directive_and_both_values_in_the_bar()
    {
        _main.ProposeAssistantChange(Suggestion());

        Assert.True(_main.HasPendingAction);
        Assert.True(_main.ShowsAssistantBar);
        Assert.Equal("TXDELAY=300 (port 1, was 0)", _main.PendingAction);
        Assert.Contains("suggests", _main.AssistantBarText);

        // Nothing has been written yet.
        Assert.False(File.Exists(ConfigPath));
        Assert.Equal(0, _main.Config.Ports[0].TxDelay);
    }

    [Fact]
    public async Task Enter_in_the_bar_writes_the_one_value_and_says_so()
    {
        _main.ProposeAssistantChange(Suggestion());

        await _main.ConfirmPendingActionCommand.ExecuteAsync(null);

        Assert.False(_main.HasPendingAction);
        Assert.Equal(300, _main.Config.Ports[0].TxDelay);

        string saved = await File.ReadAllTextAsync(ConfigPath);
        Assert.Contains("TXDELAY=300", saved);
        Assert.Contains(_main.Lines, line => line.Text.Contains("TXDELAY set to 300"));
    }

    [Fact]
    public async Task Cancel_writes_nothing()
    {
        _main.ProposeAssistantChange(Suggestion());

        _main.CancelPendingActionCommand.Execute(null);

        Assert.False(_main.HasPendingAction);
        Assert.False(File.Exists(ConfigPath));
        Assert.Equal(0, _main.Config.Ports[0].TxDelay);
    }

    [Fact]
    public async Task A_value_that_does_not_check_out_is_refused()
    {
        _main.ProposeAssistantChange(Suggestion(newValue: "not a number"));

        await _main.ConfirmPendingActionCommand.ExecuteAsync(null);

        Assert.False(_main.HasPendingAction);
        Assert.Equal(0, _main.Config.Ports[0].TxDelay);
        Assert.Contains(_main.Lines, line => line.Text.Contains("cannot be applied"));
    }

    [Fact]
    public async Task A_port_the_config_does_not_have_is_refused()
    {
        _main.ProposeAssistantChange(Suggestion(portNum: 9));

        await _main.ConfirmPendingActionCommand.ExecuteAsync(null);

        Assert.False(_main.HasPendingAction);
        Assert.Contains(_main.Lines, line => line.Text.Contains("cannot be applied"));
    }
}
