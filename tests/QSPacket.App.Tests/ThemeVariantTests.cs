using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using QSPacket.App.Services;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A light page has to be light all the way down: the framework's own buttons,
/// fields and scroll bars follow the palette, not the dark theme they shipped
/// with. Paper is the one light preset, so it is the one that shows the fault.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class ThemeVariantTests
{
    private static async Task RunUi(Func<Task> body)
    {
        // Real drawing: a capture needs pixels, not the headless stub surface.
        using var session = HeadlessUnitTestSession.StartNew(typeof(RealDataAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    [Fact]
    public Task PaperIsLightAndTheOtherPresetsAreDark() => RunUi(() =>
    {
        foreach (var preset in ThemePresets.All)
        {
            AppTheme.Apply(Application.Current, preset.Palette);

            bool light = preset.Palette.IsLight;

            Assert.Equal(light, preset.Name == "Paper");
            Assert.Equal(light ? ThemeVariant.Light : ThemeVariant.Dark,
                Application.Current!.RequestedThemeVariant);
        }

        AppTheme.Apply(Application.Current, ThemePresets.All[0].Palette);

        return Task.CompletedTask;
    });

    [Fact]
    public Task APlainButtonOnPaperTakesTheCardShade() => RunUi(() =>
    {
        var paper = ThemePresets.All.First(preset => preset.Name == "Paper").Palette;
        AppTheme.Apply(Application.Current, paper);

        var button = new Button { Content = "Apply" };
        var window = new Window { Content = button, Width = 320, Height = 160 };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        var brush = Assert.IsType<SolidColorBrush>(button.Background);

        Assert.Equal(paper.Derived()["CardBrush"], brush.Color);

        window.Close();
        AppTheme.Apply(Application.Current, ThemePresets.All[0].Palette);

        return Task.CompletedTask;
    });

    /// <summary>
    /// One picture per preset, for a reviewer to compare. The controls are the
    /// ones the framework draws: a plain button, a field, a tick box and a drop
    /// down, which is where a light page used to keep dark widgets.
    /// </summary>
    [Fact]
    [Trait("Category", "Captures")]
    public Task CaptureEveryPreset() => RunUi(() =>
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        panel.Children.Add(new Button { Content = "Apply" });
        panel.Children.Add(new TextBox { Text = "W1ABC-7" });
        panel.Children.Add(new CheckBox { Content = "Allow restricted licence classes" });
        panel.Children.Add(new ComboBox
        {
            ItemsSource = new[] { "VHF/UHF", "HF" },
            SelectedIndex = 0,
        });

        var window = new Window { Content = panel, Width = 420, Height = 260 };
        window.Show();

        foreach (var preset in ThemePresets.All)
        {
            AppTheme.Apply(Application.Current, preset.Palette);
            Dispatcher.UIThread.RunJobs();

            HeadlessCapture.Save(window, "theme-" + preset.Name.ToLowerInvariant());
        }

        window.Close();
        AppTheme.Apply(Application.Current, ThemePresets.All[0].Palette);

        return Task.CompletedTask;
    });
}
