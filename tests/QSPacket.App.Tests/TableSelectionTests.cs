using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.Services;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Rectangle = Avalonia.Controls.Shapes.Rectangle;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A selected table row is a selected place, not a healthy one and not the
/// framework's accent. Its fill is the selection shade, its words the main
/// text, and a bar marks its leading edge, in every preset.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class TableSelectionTests
{
    [Fact]
    public Task A_selected_row_takes_the_selection_shade_in_every_preset() => RunUi(() =>
    {
        MainWindowViewModel.ConfigPathOverride = Path.Combine(
            Path.GetTempPath(), "qspacket-selection-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        vm.State.NodeTable.SetSource([
            new NodeRow("W1ABC", "GREEN HILL", 1, 2),
            new NodeRow("K2DEF", "RIVER", 2, 1),
            new NodeRow("N3GHI", "HILLTOP", 3, 0),
        ]);
        vm.ShowNetworkCommand.Execute(null);
        Settle(window);

        try
        {
            DataGrid grid = ReachTable(window);

            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Settle(window);

            Assert.Equal("W1ABC", vm.State.NodeTable.Selected?.Callsign);

            foreach (var preset in ThemePresets.All)
            {
                AppTheme.Apply(Application.Current!, preset.Palette);
                Settle(window);

                DataGridRow row = grid.GetVisualDescendants().OfType<DataGridRow>()
                    .First(candidate => candidate.IsSelected);

                Rectangle fill = row.GetVisualDescendants().OfType<Rectangle>()
                    .First(candidate => candidate.Name == "BackgroundRectangle");

                Assert.Equal(1, fill.Opacity);

                var selected = (window.FindResource("SelectedSurfaceBrush") as ISolidColorBrush)?.Color;
                var actualFill = (fill.Fill as ISolidColorBrush)?.Color;

                Assert.NotNull(selected);
                Assert.Equal(selected, actualFill);
                Assert.NotEqual(Color.Parse("#FF0078D7"), actualFill);

                TextBlock text = row.GetVisualDescendants().OfType<TextBlock>()
                    .First(candidate => candidate.Name == "CellTextBlock");

                var mainText = (window.FindResource("MainTextBrush") as ISolidColorBrush)?.Color;
                Assert.NotNull(mainText);
                Assert.Equal(mainText, (text.Foreground as ISolidColorBrush)?.Color);

                Border edge = row.GetVisualDescendants().OfType<Border>()
                    .First(candidate => candidate.Name == "RowBorder");

                var indicator = (window.FindResource("SelectionIndicatorBrush") as ISolidColorBrush)?.Color;
                Assert.NotNull(indicator);
                Assert.Equal(indicator, (edge.BorderBrush as ISolidColorBrush)?.Color);
                Assert.Equal(3, edge.BorderThickness.Left);

                // The words have to read on the new fill, not only on the page.
                var surface = (window.FindResource("SelectedSurfaceColor") as Color?);
                var textColour = (window.FindResource("MainTextColor") as Color?);
                Assert.NotNull(surface);
                Assert.NotNull(textColour);
                Assert.True(
                    ThemePalette.Contrast(textColour!.Value, surface!.Value) >= 4.5,
                    preset.Name + ": main text on the selection shade is below 4.5:1");
            }
        }
        finally
        {
            AppTheme.Apply(Application.Current!, ThemePresets.All.First(theme => theme.Name == "Default").Palette);
            window.Close();
            vm.DisposeAsync().AsTask().Wait();
            MainWindowViewModel.ConfigPathOverride = null;
        }

        return Task.CompletedTask;
    });

    /// <summary>
    /// The table shows the keyboard is inside it: the grid's own edge turns to
    /// the focus ring. Checked in every preset, as the other rings are.
    /// </summary>
    [Fact]
    public Task A_focused_table_draws_the_focus_ring_in_every_preset() => RunUi(() =>
    {
        MainWindowViewModel.ConfigPathOverride = Path.Combine(
            Path.GetTempPath(), "qspacket-selection-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        vm.State.NodeTable.SetSource([
            new NodeRow("W1ABC", "GREEN HILL", 1, 2),
            new NodeRow("K2DEF", "RIVER", 2, 1),
        ]);
        vm.ShowNetworkCommand.Execute(null);
        Settle(window);

        try
        {
            DataGrid grid = ReachTable(window);

            foreach (var preset in ThemePresets.All)
            {
                AppTheme.Apply(Application.Current!, preset.Palette);
                Settle(window);

                Border edge = grid.GetVisualDescendants().OfType<Border>()
                    .First(candidate => candidate.Name == "DataGridBorder");

                var expected = (window.FindResource("FocusRingBrush") as ISolidColorBrush)?.Color;
                var actual = (edge.BorderBrush as ISolidColorBrush)?.Color;

                Assert.NotNull(expected);
                Assert.Equal(expected, actual);
                Assert.Equal(1, edge.BorderThickness.Left);
            }
        }
        finally
        {
            AppTheme.Apply(Application.Current!, ThemePresets.All.First(theme => theme.Name == "Default").Palette);
            window.Close();
            vm.DisposeAsync().AsTask().Wait();
            MainWindowViewModel.ConfigPathOverride = null;
        }

        return Task.CompletedTask;
    });

    /// <summary>
    /// The other half of the check: with the keyboard in the table and nothing
    /// chosen yet, no row may look chosen.
    /// </summary>
    [Fact]
    public Task A_focused_table_with_no_selection_selects_no_row() => RunUi(() =>
    {
        MainWindowViewModel.ConfigPathOverride = Path.Combine(
            Path.GetTempPath(), "qspacket-selection-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        vm.State.NodeTable.SetSource([
            new NodeRow("W1ABC", "GREEN HILL", 1, 2),
            new NodeRow("K2DEF", "RIVER", 2, 1),
        ]);
        vm.ShowNetworkCommand.Execute(null);
        Settle(window);

        try
        {
            DataGrid grid = ReachTable(window);

            Assert.True(grid.IsFocused, "the table did not take focus");
            Assert.Null(vm.State.NodeTable.Selected);
            Assert.DoesNotContain(grid.GetVisualDescendants().OfType<DataGridRow>(), row => row.IsSelected);
        }
        finally
        {
            window.Close();
            vm.DisposeAsync().AsTask().Wait();
            MainWindowViewModel.ConfigPathOverride = null;
        }

        return Task.CompletedTask;
    });

    /// <summary>Tab from the table's search box until the grid has the keyboard.</summary>
    private static DataGrid ReachTable(Window window)
    {
        TextBox box = window.GetVisualDescendants().OfType<TextBox>()
            .First(candidate => candidate.IsEffectivelyVisible && candidate.Name == "TableSearchBox");

        Assert.True(box.Focus(NavigationMethod.Tab), "the search box did not take focus");
        Settle(window);

        for (int step = 0; step < 10; step++)
        {
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Settle(window);

            if (window.FocusManager?.GetFocusedElement() is DataGrid grid) return grid;
        }

        throw new Xunit.Sdk.XunitException("Tab never reached the table");
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(RealDataAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}
