using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Node;
using QSPacket.Core.Services;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The bar that asks for a yes or a no before the assistant changes anything.
/// The review asked for a bar, not a modal, so the command stays on screen and
/// the console keeps working.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public class AssistantConfirmationTests
{
    private static MainWindowViewModel New() => new()
    {
        ConfigPath = Path.Combine(
            Path.GetTempPath(), "qspacket-confirm-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
    };

    [Fact]
    public async Task Nothing_waits_at_first()
    {
        await using var vm = New();

        Assert.False(vm.HasPendingAction);
        Assert.False(vm.ShowsAssistantBar);
        Assert.False(vm.IsAssistantBusy);
    }

    [Fact]
    public async Task A_waiting_action_shows_the_bar_with_the_command_on_it()
    {
        await using var vm = New();

        vm.PendingAction = "PASSWORD secret";

        Assert.True(vm.HasPendingAction);
        Assert.True(vm.ShowsAssistantBar);
        Assert.Contains("PASSWORD secret", vm.AssistantBarText);
    }

    [Fact]
    public async Task Cancel_drops_the_action_and_says_nothing_ran()
    {
        await using var vm = New();
        vm.PendingAction = "PORT 1 STOP";

        vm.CancelPendingActionCommand.Execute(null);

        Assert.False(vm.HasPendingAction);
        Assert.False(vm.ShowsAssistantBar);
        Assert.Contains(vm.Lines, line => line.Text.Contains("cancelled"));
        Assert.Contains(vm.Lines, line => line.Text.Contains("Nothing was run"));
    }

    [Fact]
    public async Task A_cancelled_action_leaves_nothing_for_a_typed_CONFIRM()
    {
        await using var vm = New();
        vm.PendingAction = "PORT 1 STOP";
        vm.CancelPendingActionCommand.Execute(null);

        vm.CommandInput = "CONFIRM";
        await vm.SendCommandCoreAsync();

        Assert.Contains(vm.Lines, line => line.Text.Contains("Nothing to confirm"));
    }

    [Fact]
    public async Task Send_is_disabled_while_the_assistant_thinks()
    {
        await using var vm = New();

        Assert.True(vm.SendCommandCommand.CanExecute(null));

        vm.IsAssistantBusy = true;

        Assert.False(vm.SendCommandCommand.CanExecute(null));
        Assert.True(vm.ShowsAssistantBar);
        Assert.Contains("working", vm.AssistantBarText);

        // The view's Enter key goes through the same guard.
        int before = vm.Lines.Count;
        vm.CommandInput = "STATUS";
        await vm.SendCommandCoreAsync();

        Assert.Equal(before, vm.Lines.Count);
        Assert.Equal("STATUS", vm.CommandInput);
    }

    [Fact]
    public async Task A_new_line_drops_a_waiting_action()
    {
        await using var vm = New();
        vm.PendingAction = "PORT 1 STOP";

        vm.CommandInput = "PORTS";
        await vm.SendCommandCoreAsync();

        Assert.False(vm.HasPendingAction);
    }

    /// <summary>
    /// Enter in the bar must actually run the gated action. The bar used to
    /// drop the processor's copy of it before sending CONFIRM, so the answer
    /// was always "Nothing to confirm." and nothing ran.
    /// </summary>
    [Fact]
    public async Task Enter_in_the_bar_runs_the_waiting_action()
    {
        await using var vm = New();

        var llm = new StubLlm
        {
            NextResponse = new LlmResponse
            {
                ToolCalls =
                [
                    new LlmToolCall
                    {
                        Name = "run_command_with_confirmation",
                        // A command the assistant may propose: the bar is what
                        // this test checks, and settings changes are not its to run.
                        Arguments = """{"command":"C GB7AAA","explanation":"Connect to GB7AAA."}""",
                    },
                ],
            },
        };

        string? ran = null;
        vm.Commands.Llm = new LlmCommandService(llm, () => vm.Config, new NodeRuntime(), cmd =>
        {
            ran = cmd;
            return "Port 1 stopped.";
        });

        vm.CommandInput = "turn off port 1";
        await vm.SendCommandCoreAsync();

        Assert.True(vm.HasPendingAction);
        Assert.Equal("C GB7AAA", vm.PendingAction);

        await vm.ConfirmPendingActionCommand.ExecuteAsync(null);

        Assert.Equal("C GB7AAA", ran);
        Assert.False(vm.HasPendingAction);
        Assert.Null(vm.Commands.PendingCommand);
        Assert.Contains(vm.Lines, line => line.Text.Contains("Connect to GB7AAA."));
        Assert.DoesNotContain(vm.Lines, line => line.Text.Contains("Nothing to confirm"));
    }

    private sealed class StubLlm : ILlmProvider
    {
        public bool IsAvailable => true;

        public LlmResponse? NextResponse { get; set; }

        public void Dispose() { }

        Task<LlmResponse> ILlmProvider.AskAsync(
            IReadOnlyList<LlmMessage> messages,
            IReadOnlyList<LlmToolDef>? tools,
            CancellationToken cancellationToken) =>
            Task.FromResult(NextResponse ?? new LlmResponse { Text = "" });
    }

    /// <summary>
    /// The bar sits above the command box and stays hidden until it is needed.
    /// </summary>
    [Fact]
    public Task The_bar_is_drawn_above_the_command_box() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-confirm-ui-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        var window = new MainWindow { DataContext = vm };
        window.Show();

        try
        {
            var bar = window.FindControl<Border>("AssistantBar");
            var commands = window.FindControl<Border>("CommandBar");
            var send = window.FindControl<Button>("SendButton");

            Assert.NotNull(bar);
            Assert.NotNull(commands);
            Assert.NotNull(send);
            Assert.False(bar.IsEffectivelyVisible);

            vm.PendingAction = "PASSWORD secret";
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(bar.IsEffectivelyVisible);

            // Both are children of the same dock panel, so Bounds share a space.
            Assert.True(bar.Bounds.Y < commands.Bounds.Y, "the bar must sit above the command box");
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}
