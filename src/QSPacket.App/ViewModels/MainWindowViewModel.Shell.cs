using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Settings;
using QSPacket.Core.Shell;
using ShellLayout = QSPacket.Core.Shell.ShellState;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The window's own arrangement: which side panels are showing, how wide they
/// are, the text size, and the Ctrl+K palette.
/// <para>
/// The saved layout is kept beside the configuration, not inside it, and every
/// value from disk goes through the limits in QSPacket.Core first, so a bad file
/// cannot leave a sysop with a window they cannot use.
/// </para>
/// </summary>
public sealed partial class MainWindowViewModel
{
    private ShellLayout _shell = new();
    private string _shellPath = "";

    /// <summary>The saved layout, for the window to read the panel widths on close.</summary>
    public ShellLayout Layout => _shell;

    public string ShellPath => _shellPath;

    // ------------------------------------------------------------ panels

    [ObservableProperty] private bool _showLeftPanel = true;

    [ObservableProperty] private bool _showRightPanel = true;

    [ObservableProperty] private bool _isFocusConsole;

    /// <summary>Focus mode is for reading: both sides go, and the console takes the room.</summary>
    public bool IsLeftPanelVisible => ShowLeftPanel && !IsFocusConsole;

    public bool IsRightPanelVisible => ShowRightPanel && !IsFocusConsole;

    public GridLength LeftColumnWidth => new(IsLeftPanelVisible ? _shell.LeftWidth : 0);

    public GridLength RightColumnWidth => new(IsRightPanelVisible ? _shell.RightWidth : 0);

    public GridLength LeftSplitterWidth => new(IsLeftPanelVisible ? 4 : 0);

    public GridLength RightSplitterWidth => new(IsRightPanelVisible ? 4 : 0);

    public string LeftPanelMenuText => ShowLeftPanel ? "Hide the left panel" : "Show the left panel";

    public string RightPanelMenuText => ShowRightPanel ? "Hide the right panel" : "Show the right panel";

    partial void OnShowLeftPanelChanged(bool value) => PanelChanged();

    partial void OnShowRightPanelChanged(bool value) => PanelChanged();

    partial void OnIsFocusConsoleChanged(bool value) => PanelChanged();

    private void PanelChanged()
    {
        OnPropertyChanged(nameof(IsLeftPanelVisible));
        OnPropertyChanged(nameof(IsRightPanelVisible));
        OnPropertyChanged(nameof(LeftColumnWidth));
        OnPropertyChanged(nameof(RightColumnWidth));
        OnPropertyChanged(nameof(LeftSplitterWidth));
        OnPropertyChanged(nameof(RightSplitterWidth));
        OnPropertyChanged(nameof(LeftPanelMenuText));
        OnPropertyChanged(nameof(RightPanelMenuText));

        SaveShell();
    }

    [RelayCommand]
    private void ToggleLeftPanel() => ShowLeftPanel = !ShowLeftPanel;

    [RelayCommand]
    private void ToggleRightPanel() => ShowRightPanel = !ShowRightPanel;

    [RelayCommand]
    private void ToggleFocusConsole() => IsFocusConsole = !IsFocusConsole;

    // ------------------------------------------------------------ text size

    /// <summary>1.0 at the shipped size; the whole window is drawn at this scale.</summary>
    public double UiScale => _shell.TextScalePercent / 100.0;

    /// <summary>
    /// The window's own scale. Applied to the root layout rather than to each
    /// font: the tables, the tiles and the labels carry their own sizes, so a
    /// scale here reaches all of them and cannot leave one behind.
    /// <para>
    /// It is one object whose values change, never a new one per notification.
    /// `LayoutTransformControl` follows a transform that changes, not a
    /// transform that is replaced: with a fresh object each time the layout
    /// stayed at the old scale while the drawing moved, so the window drew a
    /// 100% layout at 130% and cut off its right and bottom edges.
    /// </para>
    /// </summary>
    public ITransform UiTransform => _uiTransform;

    private readonly ScaleTransform _uiTransform = new(1, 1);

    /// <summary>Writes the scale into the one transform the window binds to.</summary>
    private void ApplyUiScale()
    {
        _uiTransform.ScaleX = UiScale;
        _uiTransform.ScaleY = UiScale;
    }

    /// <summary>
    /// The size the layout is designed for, in layout units. The window floor
    /// and the content's own minimum both read it from here, so the 1200x780
    /// exists in one place. The old 960x600 floor never fitted the three columns.
    /// </summary>
    public double BaseWindowWidth => ShellLimits.BaseWindowWidth;

    public double BaseWindowHeight => ShellLimits.BaseWindowHeight;

    /// <summary>
    /// The size the window opens at: the design size at 100%, and the design
    /// size grown with the text size, so a larger text still has room.
    /// </summary>
    public double StartWindowWidth => BaseWindowWidth * UiScale;

    public double StartWindowHeight => BaseWindowHeight * UiScale;

    /// <summary>
    /// The smallest window that still fits the layout at this text size. It is
    /// the design size grown with the text size, and the window scrolls if a
    /// small screen is still smaller than that.
    /// </summary>
    public double MinWindowWidth => StartWindowWidth;

    public double MinWindowHeight => StartWindowHeight;

    public string TextScaleLabel => $"Text size: {_shell.TextScalePercent}%";

    [RelayCommand]
    private void ZoomIn() => SetScale(_shell.TextScalePercent + ShellLimits.ScaleStep);

    [RelayCommand]
    private void ZoomOut() => SetScale(_shell.TextScalePercent - ShellLimits.ScaleStep);

    [RelayCommand]
    private void ZoomReset() => SetScale(100);

    private void SetScale(int percent)
    {
        _shell.TextScalePercent = ShellLimits.ClampScale(percent);

        ApplyUiScale();

        OnPropertyChanged(nameof(UiScale));
        OnPropertyChanged(nameof(UiTransform));
        OnPropertyChanged(nameof(StartWindowWidth));
        OnPropertyChanged(nameof(StartWindowHeight));
        OnPropertyChanged(nameof(MinWindowWidth));
        OnPropertyChanged(nameof(MinWindowHeight));
        OnPropertyChanged(nameof(TextScaleLabel));

        SaveShell();
    }

    // ------------------------------------------------------------ persistence

    /// <summary>Reads the saved layout and applies it. Called once, when the window opens.</summary>
    public void LoadShell()
    {
        // A copy of an older install brings its three settings files along;
        // this is the start that moves them in, before anything reads them.
        AppSettings.MigrateLegacy(ConfigPath);

        _shellPath = ShellStore.PathFor(ConfigPath);
        _shell = ShellStore.Load(_shellPath);

        ShowLeftPanel = !_shell.LeftCollapsed;
        ShowRightPanel = !_shell.RightCollapsed;
        IsFocusConsole = false;

        ApplyUiScale();

        OnPropertyChanged(nameof(UiScale));
        OnPropertyChanged(nameof(UiTransform));
        OnPropertyChanged(nameof(StartWindowWidth));
        OnPropertyChanged(nameof(StartWindowHeight));
        OnPropertyChanged(nameof(MinWindowWidth));
        OnPropertyChanged(nameof(MinWindowHeight));
        OnPropertyChanged(nameof(TextScaleLabel));
    }

    /// <summary>
    /// Records a width the sysop dragged, clamped and saved. Called after the
    /// splitter settles, not on every pixel of the drag.
    /// </summary>
    public void RecordPanelWidths(double left, double right)
    {
        if (left > 0) _shell.LeftWidth = ShellLimits.ClampLeftWidth(left);
        if (right > 0) _shell.RightWidth = ShellLimits.ClampRightWidth(right);

        OnPropertyChanged(nameof(LeftColumnWidth));
        OnPropertyChanged(nameof(RightColumnWidth));

        SaveShell();
    }

    /// <summary>Records the mailbox list width the sysop dragged.</summary>
    public void RecordMailListWidth(double width)
    {
        if (width <= 0) return;

        _shell.MailListWidth = ShellLimits.ClampMailListWidth(width);
        SaveShell();
    }

    /// <summary>
    /// Writes the layout. A failure here must not reach the console: losing a
    /// panel width is a small thing next to a window that cannot be used.
    /// </summary>
    public void SaveShell()
    {
        if (_shellPath.Length == 0) return;

        _shell.LeftCollapsed = !ShowLeftPanel;
        _shell.RightCollapsed = !ShowRightPanel;

        try
        {
            ShellStore.Save(_shellPath, _shell);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Deliberately quiet: the layout is a convenience, not a setting.
        }
    }

    // ------------------------------------------------------------ command palette

    [ObservableProperty] private bool _isPaletteOpen;

    [ObservableProperty] private string _paletteQuery = "";

    [ObservableProperty] private PaletteItem? _paletteSelection;

    public ObservableCollection<PaletteItem> PaletteItems { get; } = [];

    private IReadOnlyList<PaletteItem>? _paletteCatalogue;

    /// <summary>
    /// Every entry the palette searches: screens and node commands from Core,
    /// then one for each Setup field. Built once, because the Setup catalogue
    /// does not change while the window is open.
    /// </summary>
    private IReadOnlyList<PaletteItem> PaletteCatalogue =>
        _paletteCatalogue ??=
        [
            .. CommandPalette.Catalogue,
            .. SetupMenuViewModel.PaletteEntries(),
        ];

    private int _paletteSourceCount = CommandPalette.Catalogue.Count;

    public string PaletteStatus => PaletteItems.Count == 0
        ? "Nothing matches."
        : $"{PaletteItems.Count} of {_paletteSourceCount}";

    partial void OnPaletteQueryChanged(string value) => RefreshPalette();

    [RelayCommand]
    private void OpenPalette()
    {
        PaletteQuery = "";
        RefreshPalette();
        IsPaletteOpen = true;
    }

    [RelayCommand]
    private void ClosePalette()
    {
        IsPaletteOpen = false;
        PaletteQuery = "";
    }

    private void RefreshPalette()
    {
        // An empty box lists the screens and commands only. The Settings join the
        // search once something is typed, so they cannot bury the screens a sysop
        // opens the palette to reach.
        bool typing = !string.IsNullOrWhiteSpace(PaletteQuery);

        IReadOnlyList<PaletteItem> source = typing ? PaletteCatalogue : CommandPalette.Catalogue;
        IReadOnlyList<PaletteItem> matches = CommandPalette.Filter(PaletteQuery, source);

        PaletteItems.Clear();
        foreach (PaletteItem item in matches) PaletteItems.Add(item);

        PaletteSelection = PaletteItems.FirstOrDefault();
        _paletteSourceCount = source.Count;

        OnPropertyChanged(nameof(PaletteStatus));
    }

    /// <summary>A list with no pointer needs the arrow keys to work.</summary>
    public void MovePaletteSelection(int delta)
    {
        if (PaletteItems.Count == 0) return;

        int index = PaletteSelection is null ? -1 : PaletteItems.IndexOf(PaletteSelection);
        int next = Math.Clamp(index + delta, 0, PaletteItems.Count - 1);

        PaletteSelection = PaletteItems[next];
    }

    /// <summary>
    /// Does what the chosen entry says. A screen switches the view, a command
    /// goes through the console's own path, and a command that needs an answer
    /// is only put in the box: running half a command would ask the node a
    /// question nobody meant.
    /// </summary>
    public async Task RunPaletteItemAsync(PaletteItem? item)
    {
        if (item is null) return;

        ClosePalette();

        switch (item.Kind)
        {
            case PaletteKind.Screen:
                ShowScreen(item.Key);
                break;

            case PaletteKind.Command:
                SelectedWorkspace = ConsoleWorkspace;
                SelectedTerminal = Terminals.FirstOrDefault(t => t.IsConsole) ?? SelectedTerminal;
                CommandInput = item.Key;
                await SendCommandCoreAsync();
                break;

            case PaletteKind.Answer:
                SelectedWorkspace = ConsoleWorkspace;
                SelectedTerminal = Terminals.FirstOrDefault(t => t.IsConsole) ?? SelectedTerminal;
                CommandInput = item.Key;
                break;
        }
    }

    private void ShowScreen(string key)
    {
        if (key.StartsWith("table:", StringComparison.Ordinal))
        {
            string index = key["table:".Length..];

            // The Dashboard used to be a table in the right-hand column. It is
            // a workspace now, and its old key stays because that is the key
            // every palette entry and saved habit knows.
            if (index == "7")
            {
                SelectedWorkspace = DashboardWorkspace;
                return;
            }

            // The tables are one workspace, so a table key also says where to be.
            SelectedWorkspace = NetworkWorkspace;
            State.SelectTableCommand.Execute(index);
            return;
        }

        // A section of Setup uses the same route as the Setup menu, so the
        // palette and the menu open the same window on the same section.
        if (key.StartsWith("setup:", StringComparison.Ordinal))
        {
            OpenSetupSection(key["setup:".Length..]);
            return;
        }

        switch (key)
        {
            case "dashboard":
                SelectedWorkspace = DashboardWorkspace;
                break;

            case "network":
                SelectedWorkspace = NetworkWorkspace;
                break;

            case "console":
                SelectedWorkspace = ConsoleWorkspace;
                SelectedTerminal = Terminals.FirstOrDefault(t => t.IsConsole) ?? SelectedTerminal;
                break;

            // The window entries go through the same commands the menu uses,
            // so a palette entry and a menu item cannot diverge.
            case "setup":
                OpenSetupMenuCommand.Execute(null);
                break;

            case "wizard":
                OpenSetupWizardCommand.Execute(null);
                break;

            case "applications":
                OpenApplicationsCommand.Execute(null);
                break;

            case "users":
                OpenUserDirectoryCommand.Execute(null);
                break;

            case "log":
                OpenLogCommand.Execute(null);
                break;

            case "forwarding":
                OpenForwardingCommand.Execute(null);
                break;

            case "topology":
                OpenTopologyCommand.Execute(null);
                break;

            case "map":
                OpenMapCommand.Execute(null);
                break;

            case "statistics":
                OpenStatisticsCommand.Execute(null);
                break;

            case "mailbox":
                ShowMailbox();
                break;

            case "webpage":
                OpenWebPage();
                break;
        }
    }
}
