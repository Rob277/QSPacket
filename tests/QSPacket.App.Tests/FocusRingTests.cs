using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.Services;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Keyboard focus is drawn, and it is drawn in the palette's focus shade on the
/// part that paints the edge. Hover has its own shade and a selected row has
/// its own; a keyboard user must be able to tell the three apart.
/// <para>
/// The test reads the template part after focusing the real control, so a style
/// that names the shade but never reaches the part fails here.
/// </para>
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class FocusRingTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    private sealed record Row(string Call, string Note);

    [Fact]
    public Task EveryControlShowsTheFocusRingInEveryPreset() => RunUi(() =>
    {
        var textBox = new TextBox { Text = "W1ABC" };
        var button = new Button { Content = "Apply" };
        var check = new CheckBox { Content = "Allow restricted licence classes" };
        var radio = new RadioButton { Content = "VHF/UHF" };
        var combo = new ComboBox { ItemsSource = new[] { "VHF/UHF", "HF" }, SelectedIndex = 0 };
        var grid = new DataGrid
        {
            ItemsSource = new[] { new Row("W1ABC", "first"), new Row("K2DEF", "second") },
            Columns =
            {
                new DataGridTextColumn { Header = "Call", Binding = new Binding(nameof(Row.Call)) },
            },
            Height = 120,
        };

        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
        panel.Children.Add(textBox);
        panel.Children.Add(button);
        panel.Children.Add(check);
        panel.Children.Add(radio);
        panel.Children.Add(combo);
        panel.Children.Add(grid);

        var window = new Window { Content = panel, Width = 420, Height = 460 };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            foreach (var preset in ThemePresets.All)
            {
                AppTheme.Apply(Application.Current, preset.Palette);
                Dispatcher.UIThread.RunJobs();

                var ring = (window.FindResource("FocusRingBrush") as ISolidColorBrush)?.Color;
                Assert.NotNull(ring);

                Ring(textBox, "PART_BorderElement", preset.Name, ring!.Value);
                Ring(button, "PART_ContentPresenter", preset.Name, ring.Value);
                Ring(check, "NormalRectangle", preset.Name, ring.Value);
                Ring(radio, "OuterEllipse", preset.Name, ring.Value);
                Ring(combo, "Background", preset.Name, ring.Value);
                Ring(grid, "DataGridBorder", preset.Name, ring.Value);
            }
        }
        finally
        {
            AppTheme.Apply(Application.Current, ThemePresets.All[0].Palette);
            window.Close();
        }

        return Task.CompletedTask;
    });

    /// <summary>Focuses the control and checks the named template part's edge.</summary>
    private static void Ring(Control control, string partName, string preset, Color ring)
    {
        control.Focus();
        Dispatcher.UIThread.RunJobs();

        Control? part = control.GetVisualDescendants()
            .OfType<Control>()
            .FirstOrDefault(candidate => candidate.Name == partName);

        Assert.True(part is not null, $"{preset}: {control.GetType().Name} has no part named {partName}");

        Color? actual = part switch
        {
            Shape shape => (shape.Stroke as ISolidColorBrush)?.Color,
            Border border => (border.BorderBrush as ISolidColorBrush)?.Color,
            ContentPresenter presenter => (presenter.BorderBrush as ISolidColorBrush)?.Color,
            _ => null,
        };

        Assert.True(actual is not null,
            $"{preset}: {control.GetType().Name} draws no edge on {partName}");

        Assert.True(actual == ring,
            $"{preset}: {control.GetType().Name} focus edge is {actual}, not the focus ring {ring}");
    }
}
