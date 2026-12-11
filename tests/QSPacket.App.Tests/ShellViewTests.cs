using QSPacket.App.ViewModels;
using QSPacket.Core.Shell;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The window's arrangement and the palette, from the view model's side. The
/// limits and the matching rule are covered in Core; these check the wiring a
/// window would use.
/// </summary>
public class ShellViewTests
{
    private static string TempConfigPath() =>
        Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "qspacket.cfg");

    private static MainWindowViewModel Window(out string configPath)
    {
        configPath = TempConfigPath();
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);

        return new MainWindowViewModel { ConfigPath = configPath };
    }

    [Fact]
    public void TheSidebarShowsAtFirst()
    {
        MainWindowViewModel vm = Window(out _);

        Assert.False(vm.IsSidebarCollapsed);
        Assert.Equal(MainWindowViewModel.SidebarWidth, vm.SidebarColumnWidth.Value);
        Assert.Equal("Hide the sidebar", vm.SidebarMenuText);
    }

    [Fact]
    public void CollapsingTheSidebarLeavesTheRail()
    {
        MainWindowViewModel vm = Window(out _);

        vm.ToggleSidebarCommand.Execute(null);

        Assert.True(vm.IsSidebarCollapsed);
        Assert.Equal(MainWindowViewModel.SidebarRailWidth, vm.SidebarColumnWidth.Value);
        Assert.Equal("Show the sidebar", vm.SidebarMenuText);

        vm.ToggleSidebarCommand.Execute(null);

        Assert.Equal(MainWindowViewModel.SidebarWidth, vm.SidebarColumnWidth.Value);
    }

    [Fact]
    public void FocusingTheConsoleOpensItAndShrinksTheSidebar()
    {
        MainWindowViewModel vm = Window(out _);

        vm.FocusConsoleCommand.Execute(null);

        Assert.True(vm.IsConsoleWorkspace);
        Assert.True(vm.IsSidebarCollapsed);

        // The rail keeps a way back, so this is not a state to get lost in.
        vm.ToggleSidebarCommand.Execute(null);

        Assert.False(vm.IsSidebarCollapsed);
    }

    [Fact]
    public void TheTextSizeStepsAndStopsAtTheEnds()
    {
        MainWindowViewModel vm = Window(out _);

        Assert.Equal(1.0, vm.UiScale);
        Assert.Equal("Text size: 100%", vm.TextScaleLabel);

        vm.ZoomInCommand.Execute(null);
        Assert.Equal(1.1, vm.UiScale);
        Assert.Equal("Text size: 110%", vm.TextScaleLabel);

        vm.ZoomOutCommand.Execute(null);
        Assert.Equal(1.0, vm.UiScale);

        for (int i = 0; i < 20; i++) vm.ZoomInCommand.Execute(null);
        Assert.Equal(1.6, vm.UiScale);

        vm.ZoomResetCommand.Execute(null);
        Assert.Equal(1.0, vm.UiScale);
    }

    [Fact]
    public void ADraggedWidthIsClampedAndRemembered()
    {
        MainWindowViewModel vm = Window(out string configPath);
        vm.LoadShell();

        vm.RecordPanelWidths(5000, 100);

        ShellState saved = ShellStore.Load(ShellStore.PathFor(configPath));

        Assert.Equal(ShellLimits.MaxLeftWidth, saved.LeftWidth);
        Assert.Equal(ShellLimits.MinRightWidth, saved.RightWidth);
    }

    [Fact]
    public void ASavedLayoutIsRestored()
    {
        MainWindowViewModel vm = Window(out string configPath);

        ShellStore.Save(ShellStore.PathFor(configPath), new ShellState
        {
            LeftCollapsed = true,
            RightWidth = 420,
            TextScalePercent = 120,
        });

        vm.LoadShell();

        Assert.True(vm.IsSidebarCollapsed);
        Assert.Equal(1.2, vm.UiScale);

        // The keys an older build wrote are read and written back unchanged.
        vm.SaveShell();
        ShellState saved = ShellStore.Load(ShellStore.PathFor(configPath));

        Assert.Equal(420, saved.RightWidth);
        Assert.Equal(ShellLimits.DefaultLeftWidth, saved.LeftWidth);
    }

    /// <summary>
    /// An empty box shows every screen and node command. The Setup fields are
    /// left out until something is typed: seventy rows of settings would push
    /// the screens off the list a sysop opens the palette to reach.
    /// </summary>
    [Fact]
    public void ThePaletteOpensWithEveryScreenAndCommand()
    {
        MainWindowViewModel vm = Window(out _);

        vm.OpenPaletteCommand.Execute(null);

        Assert.True(vm.IsPaletteOpen);
        Assert.Equal(CommandPalette.Catalogue.Count, vm.PaletteItems.Count);
        Assert.DoesNotContain(vm.PaletteItems, item => item.Key.Count(c => c == ':') == 2);
        Assert.NotNull(vm.PaletteSelection);
    }

    [Fact]
    public void TypingADirectiveFindsTheSettingInThePalette()
    {
        MainWindowViewModel vm = Window(out _);
        vm.OpenPaletteCommand.Execute(null);

        vm.PaletteQuery = "PTTMETHOD";

        Assert.Contains(vm.PaletteItems, item => item.Key == "setup:Ports:PTTMETHOD");
    }

    [Fact]
    public void TypingNarrowsThePalette()
    {
        MainWindowViewModel vm = Window(out _);
        vm.OpenPaletteCommand.Execute(null);

        vm.PaletteQuery = "port";

        Assert.Equal("PORTS", vm.PaletteItems[0].Title);
        Assert.Equal(vm.PaletteItems[0], vm.PaletteSelection);
    }

    [Fact]
    public void TheArrowKeysStopAtTheEnds()
    {
        MainWindowViewModel vm = Window(out _);
        vm.OpenPaletteCommand.Execute(null);
        vm.PaletteQuery = "table";

        vm.MovePaletteSelection(-5);
        Assert.Equal(vm.PaletteItems[0], vm.PaletteSelection);

        vm.MovePaletteSelection(500);
        Assert.Equal(vm.PaletteItems[^1], vm.PaletteSelection);
    }

    /// <summary>Half a command in the box is a question, not an action.</summary>
    [Fact]
    public async Task ACommandThatNeedsAnAnswerOnlyFillsTheBox()
    {
        MainWindowViewModel vm = Window(out _);
        vm.OpenPaletteCommand.Execute(null);
        vm.PaletteQuery = "connect";

        await vm.RunPaletteItemAsync(vm.PaletteItems[0]);

        Assert.Equal("C ", vm.CommandInput);
        Assert.False(vm.IsPaletteOpen);
    }

    [Fact]
    public async Task AScreenEntryOpensItsWorkspace()
    {
        MainWindowViewModel vm = Window(out _);
        vm.OpenPaletteCommand.Execute(null);
        vm.PaletteQuery = "dashboard";

        await vm.RunPaletteItemAsync(vm.PaletteItems[0]);

        // The Dashboard was table 7; it is the landing workspace now, and the
        // palette's old key still reaches it.
        Assert.True(vm.IsDashboardWorkspace);
        Assert.False(vm.IsPaletteOpen);
    }

    /// <summary>A table entry has to open Network, not leave the sysop on another page.</summary>
    [Fact]
    public async Task ATableEntryOpensTheNetworkWorkspace()
    {
        MainWindowViewModel vm = Window(out _);
        vm.OpenPaletteCommand.Execute(null);
        vm.PaletteQuery = "nodes table";

        await vm.RunPaletteItemAsync(vm.PaletteItems[0]);

        Assert.True(vm.IsNetworkWorkspace);
        Assert.Equal(0, vm.State.SelectedTableIndex);
    }

    /// <summary>
    /// A palette entry that opens a window must really open it: the key it
    /// carries is the name the window switches on. A typo here would leave the
    /// entry looking right and doing nothing.
    /// </summary>
    [Fact]
    public async Task EveryWindowEntryInThePaletteOpensItsWindow()
    {
        string[] windows =
            ["setup", "wizard", "applications", "users", "log", "forwarding", "topology", "map", "statistics"];

        foreach (string window in windows)
        {
            MainWindowViewModel vm = Window(out _);

            string? asked = null;
            vm.WindowRequested += (_, which) => asked = which;

            PaletteItem item = Assert.Single(CommandPalette.Filter(window),
                i => i.Kind == PaletteKind.Screen && i.Key == window);

            await vm.RunPaletteItemAsync(item);

            Assert.Equal(window, asked);
            Assert.False(vm.IsPaletteOpen);
        }
    }

    /// <summary>
    /// A sysop who never opens a menu can still reach every Setup section. The
    /// key uses the same "setup:" route as the menu, and the section name must
    /// match a section of the window.
    /// </summary>
    [Fact]
    public void EverySetupSectionIsOfferedByThePalette()
    {
        string[] sections =
            ["station", "start", "ports", "beacons", "network", "callsigns", "models", "theme"];

        foreach (string section in sections)
        {
            string key = "setup:" + section;
            PaletteItem item = Assert.Single(CommandPalette.Catalogue, i => i.Key == key);

            Assert.Equal(PaletteKind.Screen, item.Kind);
            Assert.Contains(section, item.Title, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ASetupSectionEntryOpensThatSection()
    {
        MainWindowViewModel vm = Window(out _);
        string? asked = null;
        vm.WindowRequested += (_, which) => asked = which;

        vm.OpenPaletteCommand.Execute(null);
        vm.PaletteQuery = "setup:network";

        await vm.RunPaletteItemAsync(vm.PaletteItems[0]);

        Assert.Equal("setup:network", asked);
        Assert.False(vm.IsPaletteOpen);
    }

    [Fact]
    public void ClosingThePaletteClearsTheSearch()
    {
        MainWindowViewModel vm = Window(out _);
        vm.OpenPaletteCommand.Execute(null);
        vm.PaletteQuery = "nodes";

        vm.ClosePaletteCommand.Execute(null);

        Assert.False(vm.IsPaletteOpen);
        Assert.Equal("", vm.PaletteQuery);
    }
}
