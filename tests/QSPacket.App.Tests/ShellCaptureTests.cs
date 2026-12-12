using Avalonia.Headless;
using Avalonia.Threading;
using QSPacket.App.Services;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// One picture of the shell for a reviewer, written to
/// <c>docs/ui-redesign/captures/</c>.
/// <para>
/// The frame must not be blank: a render that fails halfway still returns an
/// image, and an empty one has been committed as proof before. Real drawing is
/// on here, because the headless stub surface draws nothing to save.
/// </para>
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
[Trait("Category", "Captures")]
public sealed class ShellCaptureTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(RealDataAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    [Fact]
    public Task CaptureTheShell() => RunUi(() =>
    {
        MainWindowViewModel.ConfigPathOverride = Path.Combine(
            Path.GetTempPath(), "qspacket-capture-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        AppTheme.Apply(Avalonia.Application.Current, ThemePresets.All[0].Palette);

        var main = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = main,
            Width = 1200,
            Height = 780,
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            HeadlessCapture.Save(window, "shell-main");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            MainWindowViewModel.ConfigPathOverride = null;
        }

        return Task.CompletedTask;
    });
}
