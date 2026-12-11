using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.Services;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The palette as it reaches the window. The theme tests cover the colours;
/// this checks that a window's styled parts follow them, which is what the
/// Theme tab promises when it previews a change.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class ThemeWindowTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    /// <summary>The colour a styled control was painted with.</summary>
    private static Color Colour(Control control) =>
        Assert.IsType<SolidColorBrush>(control.GetValue(Border.BackgroundProperty)).Color;

    [Fact]
    public Task AChangedSurface_RepaintsACard() => RunUi(async () =>
    {
        try
        {
            var card = new Border();
            card.Classes.Add("card");

            var window = new Window { Content = card };
            window.Show();

            Color before = Colour(card);

            var palette = ThemePalette.Default;
            palette.Surface = "#401010";
            AppTheme.Apply(Application.Current, palette);

            Assert.NotEqual(before, Colour(card));
        }
        finally
        {
            AppTheme.Apply(Application.Current, ThemePalette.Default);
        }

        await Task.CompletedTask;
    });

    [Fact]
    public Task APlainButtonTakesThePalette() => RunUi(async () =>
    {
        try
        {
            AppTheme.Apply(Application.Current, ThemePresets.All.First(p => p.Name == "Paper").Palette);

            var button = new Button { Content = "Send" };
            var window = new Window { Content = button };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Color background = Presenter(button).Background is SolidColorBrush brush
                ? brush.Color
                : Colors.Transparent;

            Color expected = ThemePresets.All.First(p => p.Name == "Paper").Palette
                .Tokens()["PrimarySurface"];

            Assert.True(background == expected, $"the button is {background}, not {expected}.");
        }
        finally
        {
            AppTheme.Apply(Application.Current, ThemePalette.Default);
        }

        await Task.CompletedTask;
    });

    private static ContentPresenter Presenter(Control control) =>
        control.GetVisualDescendants().OfType<ContentPresenter>()
            .First(p => p.Name == "PART_ContentPresenter");

    [Fact]
    public Task AChangedAccent_RepaintsASelectedTab() => RunUi(async () =>
    {
        try
        {
            var tab = new TabItem { Header = "Ports", IsSelected = true };
            var window = new Window { Content = tab };
            window.Show();

            Color before = Colour(tab);

            var palette = ThemePalette.Default;
            palette.Accent = "#D8A657";
            AppTheme.Apply(Application.Current, palette);

            Assert.NotEqual(before, Colour(tab));
        }
        finally
        {
            AppTheme.Apply(Application.Current, ThemePalette.Default);
        }

        await Task.CompletedTask;
    });
}
