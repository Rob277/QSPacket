using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using QSPacket.App.Services;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The command line is a field like any other, so it keeps the field's edge.
/// <para>
/// It once set the faint card shade on itself, which overrode anything else and
/// left the one box a sysop types into looking disabled. This reads the real
/// window: a style that names the shade is not proof, the control's own border
/// is.
/// </para>
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class CommandLineBoxTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    [Fact]
    public Task TheCommandLineTakesTheUsableEdge() => RunUi(() =>
    {
        var palette = ThemePresets.All.First(preset => preset.Name == "Night").Palette;
        AppTheme.Apply(Application.Current, palette);

        var main = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = main,
            Width = 1200,
            Height = 780,
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        var box = window.FindControl<TextBox>("CommandBox");

        Assert.NotNull(box);

        var brush = Assert.IsType<SolidColorBrush>(box.BorderBrush);

        Assert.Equal(palette.Derived()["ControlBorderBrush"], brush.Color);

        window.Close();

        return Task.CompletedTask;
    });
}
