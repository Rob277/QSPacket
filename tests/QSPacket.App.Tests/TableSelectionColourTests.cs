using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.Services;
using Xunit;
using Rectangle = Avalonia.Controls.Shapes.Rectangle;

namespace QSPacket.App.Tests;

/// <summary>
/// A selected table row is a selected place, not a healthy one and not the
/// framework's accent. Its fill is the palette's selection shade and its words
/// are the main text, in every preset.
/// <para>
/// The table is built here rather than taken from a page, so this test says
/// nothing about the layout and holds only the colour rule.
/// </para>
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class TableSelectionColourTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    private sealed record Row(string Call, string Note);

    [Fact]
    public Task A_selected_row_takes_the_selection_shade_in_every_preset() => RunUi(() =>
    {
        var grid = new DataGrid
        {
            ItemsSource = new[] { new Row("W1ABC", "first"), new Row("K2DEF", "second") },
            Columns =
            {
                new DataGridTextColumn { Header = "Call", Binding = new Binding(nameof(Row.Call)) },
                new DataGridTextColumn { Header = "Note", Binding = new Binding(nameof(Row.Note)) },
            },
            SelectedIndex = 0,
            Height = 200,
        };

        var window = new Window { Content = grid, Width = 420, Height = 220 };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            foreach (var preset in ThemePresets.All)
            {
                AppTheme.Apply(Application.Current, preset.Palette);
                Dispatcher.UIThread.RunJobs();

                DataGridRow row = grid.GetVisualDescendants().OfType<DataGridRow>()
                    .First(candidate => candidate.IsSelected);

                Rectangle fill = row.GetVisualDescendants().OfType<Rectangle>()
                    .First(candidate => candidate.Name == "BackgroundRectangle");

                Assert.Equal(1, fill.Opacity);

                var selected = (window.FindResource("SelectedBrush") as ISolidColorBrush)?.Color;
                var text = (window.FindResource("TextBrush") as ISolidColorBrush)?.Color;

                Assert.NotNull(selected);
                Assert.NotNull(text);
                Assert.Equal(selected, (fill.Fill as ISolidColorBrush)?.Color);
                Assert.NotEqual(Color.Parse("#FF0078D7"), (fill.Fill as ISolidColorBrush)?.Color);

                foreach (var cell in row.GetVisualDescendants().OfType<DataGridCell>())
                    Assert.Equal(text, (cell.Foreground as ISolidColorBrush)?.Color);

                // The words have to read on the new fill, not only on the page.
                Assert.True(
                    ThemePalette.Contrast(text!.Value, selected!.Value) >= 4.5,
                    preset.Name + ": text on the selection shade is " +
                    ThemePalette.Contrast(text.Value, selected.Value).ToString("0.00") + ":1, below 4.5:1");
            }
        }
        finally
        {
            AppTheme.Apply(Application.Current, ThemePresets.All.First(theme => theme.Name == "Default").Palette);
            window.Close();
        }

        return Task.CompletedTask;
    });
}
