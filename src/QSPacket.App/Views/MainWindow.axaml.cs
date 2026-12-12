using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.Core.Bbs;
using QSPacket.Core.Config;
using QSPacket.Core.ConsoleTools;

namespace QSPacket.App.Views;

public partial class MainWindow : Window
{
    private SetupWizardWindow? _wizard;
    private SetupMenuWindow? _setup;

    /// <summary>
    /// Fits the window to the screen it opens on. At 125% display scaling a
    /// 1366x768 laptop has about 1093x614 layout units, which is smaller than
    /// the default 1200x780: without this the bottom of the window sits under
    /// the task bar and the status line cannot be read.
    /// </summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // From here, a line that arrives while the console is off screen is
        // counted for the Console badge. Lines from before the window opened
        // are on screen already, so they are not.
        if (DataContext is MainWindowViewModel shown) shown.NoteWindowShown();
        Dispatcher.UIThread.Post(HookConsoleScroll, DispatcherPriority.Background);

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;

        double scaling = screen.Scaling <= 0 ? 1 : screen.Scaling;
        double roomWidth = screen.WorkingArea.Width / scaling - 16;
        double roomHeight = screen.WorkingArea.Height / scaling - 16;

        if (roomWidth <= 0 || roomHeight <= 0) return;

        // A text size above 100% makes the layout larger, and the floor with it.
        // The floor is lowered to the screen, or the window could not be sized
        // to fit at all; the content still scales and can scroll in its panels.
        if (MinWidth > roomWidth) MinWidth = roomWidth;
        if (MinHeight > roomHeight) MinHeight = roomHeight;

        if (Width > roomWidth) Width = roomWidth;
        if (Height > roomHeight) Height = roomHeight;
    }
    private ApplicationsWindow? _applications;
    private LogWindow? _log;
    private ForwardingWindow? _forwarding;

    /// <summary>
    /// The log window reads the file the node is still writing, so it is opened
    /// as a second view rather than as a copy: no lock, no edit, no restart.
    /// </summary>
    private void ShowLog(MainWindowViewModel vm)
    {
        if (_log is { IsVisible: true })
        {
            _log.Activate();
            return;
        }

        try
        {
            _log = new LogWindow { DataContext = new LogWindowViewModel(vm.ConfigPath) };
            _log.Closed += (_, _) => _log = null;
            _log.Show(this);
        }
        catch (Exception ex)
        {
            _log = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the log: {ex.Message}");
        }
    }

    private UserDirectoryWindow? _users;

    /// <summary>
    /// The user directory edits the store the mailbox reads on the next login,
    /// so a block saved here is a block at the door. It needs the mailbox up.
    /// </summary>
    private void ShowUsers(MainWindowViewModel vm)
    {
        if (_users is { IsVisible: true })
        {
            _users.Activate();
            return;
        }

        if (vm.BbsUsers is not { } users)
        {
            vm.AppendLine(ConsoleLineKind.Warning,
                "The mailbox is not running, so there is no user list to show. " +
                "Add a BBS application, then reload the configuration.");
            return;
        }

        try
        {
            _users = new UserDirectoryWindow { DataContext = new UserDirectoryViewModel(users) };
            _users.AskBeforeBlocking();
            _users.Closed += (_, _) => _users = null;
            _users.Show(this);
        }
        catch (Exception ex)
        {
            _users = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the user directory: {ex.Message}");
        }
    }

    /// <summary>
    /// The forwarding window reads the live node once a second, so it is a
    /// second view of the same state and never a copy that can go stale.
    /// </summary>
    private void ShowForwarding(MainWindowViewModel vm)
    {
        if (_forwarding is { IsVisible: true })
        {
            _forwarding.Activate();
            return;
        }

        try
        {
            _forwarding = new ForwardingWindow
            {
                DataContext = new ForwardingWindowViewModel(vm.BuildForwardingReport, vm.ForwardingControls()),
            };

            _forwarding.Closed += (_, _) => _forwarding = null;
            _forwarding.Show(this);
        }
        catch (Exception ex)
        {
            _forwarding = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the forwarding queue: {ex.Message}");
        }
    }

    private TopologyWindow? _topology;

    /// <summary>
    /// The topology window is another reading of the live table, refreshed once
    /// a second, so it can never show a route the engine has already dropped.
    /// </summary>
    private void ShowTopology(MainWindowViewModel vm)
    {
        if (_topology is { IsVisible: true })
        {
            _topology.Activate();
            return;
        }

        try
        {
            _topology = new TopologyWindow
            {
                DataContext = new TopologyWindowViewModel(vm.BuildTopologyReport),
            };

            _topology.Closed += (_, _) => _topology = null;
            _topology.Show(this);
        }
        catch (Exception ex)
        {
            _topology = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the topology: {ex.Message}");
        }
    }

    private StatisticsWindow? _statisticsWindow;

    /// <summary>
    /// The statistics window reads the same file the collector writes, so it is
    /// a second view of one record rather than a copy that can drift.
    /// </summary>
    private void ShowStatistics(MainWindowViewModel vm)
    {
        if (_statisticsWindow is { IsVisible: true })
        {
            _statisticsWindow.Activate();
            return;
        }

        try
        {
            _statisticsWindow = new StatisticsWindow
            {
                DataContext = new StatisticsWindowViewModel(vm.BuildStatisticsReport),
            };

            _statisticsWindow.Closed += (_, _) => _statisticsWindow = null;
            _statisticsWindow.Show(this);
        }
        catch (Exception ex)
        {
            _statisticsWindow = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the statistics: {ex.Message}");
        }
    }

    private MapWindow? _map;

    /// <summary>
    /// The map window plots what the node can place, refreshed once a second.
    /// It reads and draws; no point on it is ever a guess.
    /// </summary>
    private void ShowMap(MainWindowViewModel vm)
    {
        if (_map is { IsVisible: true })
        {
            _map.Activate();
            return;
        }

        try
        {
            _map = new MapWindow
            {
                DataContext = new MapWindowViewModel(vm.BuildMapReport),
            };

            _map.Closed += (_, _) => _map = null;
            _map.Show(this);
        }
        catch (Exception ex)
        {
            _map = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the map: {ex.Message}");
        }
    }

    private AboutWindow? _about;
    private readonly DispatcherTimer _yappTimer;

    /// <summary>
    /// Set once the console's tools are wired. The data context can be set more
    /// than once, and a second subscription would scroll twice and open two menus.
    /// </summary>
    private bool _consoleToolsHooked;

    public MainWindow()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => HookMonitor();

        // The Dashboard reads the width it has, not the width the design asks
        // for, so two columns can become one on a small screen.
        SizeChanged += (_, e) =>
        {
            if (DataContext is MainWindowViewModel vm) vm.WindowWidth = e.NewSize.Width;
        };

        // YAPP's engine is sans-I/O, so its inactivity timer has to be driven
        // from somewhere. A tick with no transfer running does nothing.
        _yappTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(1),
            DispatcherPriority.Background,
            (_, _) => ViewModel?.TickYapp(TimeSpan.FromSeconds(1)));

        _yappTimer.Start();

        // Typed echo collects in a session's buffer until it is published. A
        // few times a second is fast enough to read as typing, and far cheaper
        // than rebuilding the conversation for every character.
        _terminalTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(100),
            DispatcherPriority.Background,
            (_, _) => FlushTerminals());
        _terminalTimer.Start();

        // The Dashboard refreshes itself, because a tile that only changes when
        // something else happens is a tile a sysop stops trusting.
        // The same tick samples the daily statistics: one timer, one reading of
        // the same counters, so the table and the file cannot disagree.
        _dashboardTimer.Tick += (_, _) =>
        {
            // The bar's own success line ends on this tick, so the node summary
            // comes back on its own after about eight seconds.
            ViewModel?.StatusBar.Expire(DateTimeOffset.Now);
            ViewModel?.RefreshDashboard();
            ViewModel?.TickStatistics();
        };
        _dashboardTimer.Start();

        Closed += (_, _) =>
        {
            _yappTimer.Stop();
            _terminalTimer.Stop();
            _dashboardTimer.Stop();
        };

        Closing += OnClosingAsync;
    }

    private readonly DispatcherTimer _terminalTimer;

    /// <summary>
    /// The Dashboard's reading. One second is fast enough to watch a rate move and
    /// slow enough that the copy of a few counters costs nothing; the view model
    /// does no waiting, so a slow port cannot hold the tick.
    /// </summary>
    private readonly DispatcherTimer _dashboardTimer =
        new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => { });

    /// <summary>Publishes any echo a session is holding back.</summary>
    private void FlushTerminals()
    {
        if (ViewModel is not { } vm) return;

        foreach (var tab in vm.Terminals.ToList())
        {
            if (tab.HasPendingOutput) tab.Flush();
        }
    }

    /// <summary>Set once the sysop has agreed to end the live work.</summary>
    private bool _exitConfirmed;

    /// <summary>Set while the exit prompt is open, so it cannot stack.</summary>
    private bool _askingToExit;

    /// <summary>
    /// Asks before closing while a session or a forwarding run is live, since
    /// closing ends those connections. Everything else closes without a
    /// prompt: a node that has nothing on the air has nothing to lose.
    /// </summary>
    private async void OnClosingAsync(object? sender, WindowClosingEventArgs e)
    {
        if (_exitConfirmed || _askingToExit) return;
        if (ViewModel?.LiveWorkSummary() is not { } summary) return;

        e.Cancel = true;
        _askingToExit = true;

        try
        {
            bool confirmed = await ConfirmDialog.ShowAsync(
                this,
                "Stop the node?",
                $"Closing QSPacket ends this work: {summary}",
                "Stop the node");

            if (!confirmed) return;

            _exitConfirmed = true;
            Close();
        }
        finally
        {
            _askingToExit = false;
        }
    }

    /// <summary>Picks a file and starts sending it with YAPP.</summary>
    private async void OnYappSendClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Send a file with YAPP",
                AllowMultiple = false,
            });

            if (files.Count == 0) return;

            vm.SendYappFile(files[0].Path.LocalPath);
        }
        catch (Exception ex)
        {
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the file picker: {ex.Message}");
        }
    }

    /// <summary>
    /// Keeps the traffic monitor pinned to the newest frame as it arrives, the
    /// same way the console follows its own output.
    /// </summary>
    private void HookMonitor()
    {
        if (DataContext is not MainWindowViewModel vm) return;

        HookShell(vm);

        // A restart drops the link, so it asks first. The dialog owns the yes.
        vm.ConfirmRestartAsync = (id, message) =>
            ConfirmDialog.ShowAsync(this, $"Restart {id}?", message, "Restart");

        vm.ConfirmCloseAsync = (call, message) =>
            ConfirmDialog.ShowAsync(this, $"Close the session with {call}?", message, "Close it");

        // Both traces follow their newest row. Watching the collections rather
        // than a display string means nothing has to be rebuilt to notice.
        vm.Monitor.Lines.CollectionChanged += (_, _) => ScrollMonitorToEnd();
        vm.Console.Lines.CollectionChanged += (_, _) => OnConsoleLinesChanged(vm);

        vm.Monitor.RequestSavePathAsync = PickMonitorSavePathAsync;

        // The table toolbar's actions. Each one either opens something the
        // sysop can see and cancel, or is read-only; none of them transmits.
        vm.State.RequestSavePathAsync = PickTableSavePathAsync;
        vm.State.CopyText = CopyText;
        vm.State.ConnectToCallAsync = call =>
        {
            vm.OpenConnectFor(call);
            return Task.CompletedTask;
        };
        vm.State.LookupLicenceAsync = call => LookupLicenceAsync(vm, call);
        vm.State.ComposeMailFor = call => StartMailTo(vm, call);

        // The row hint reads the cache and nothing else: passing the pointer
        // over a table must never start a lookup.
        vm.State.LicenceHintFor = call =>
            QSPacket.Core.Tables.LicenseTooltip.From(
                vm.Licenses is { } licences && licences.TryGetCached(call, out var record)
                    ? record
                    : null);

        // The sessions strip shows the class word from the same cache, for the
        // same reason: a strip that refreshes every second must never look up.
        vm.State.LicenceWordFor = call =>
            QSPacket.Core.Tables.LicenseTooltip.Word(
                vm.Licenses is { } licences && licences.TryGetCached(call, out var record)
                    ? record
                    : null);

        // The one-station panel's mail. Reading is not handling, so nothing
        // here marks a message read or moves it.
        vm.State.MailForCall = call =>
            QSPacket.Core.Bbs.MailboxLines.ForCall(vm.BbsStore?.All ?? [], call);

        HookConsoleTools(vm);
    }

    /// <summary>
    /// The console's own tools: the pause, the find bar, the history search and
    /// the actions from a right-click. Each is a few lines and the rules behind
    /// them are in QSPacket.Core, so this only moves focus and scrolls.
    /// </summary>
    private void HookConsoleTools(MainWindowViewModel vm)
    {
        if (_consoleToolsHooked) return;
        _consoleToolsHooked = true;

        vm.Console.ResumeScrollRequested += (_, _) => ScrollConsoleToEnd();
        vm.Console.NewestRequested += (_, _) => ScrollConsoleToLast();
        vm.Console.FindMatchRequested += (_, index) => ScrollConsoleToLine(index);

        // Focus is given on the next pass: the bar has to be laid out before a
        // box inside it can take the keyboard.
        vm.Console.FindOpened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            var box = this.FindControl<TextBox>("FindBox");
            box?.Focus();
            box?.SelectAll();
        });

        vm.Console.HistoryOpened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            var box = this.FindControl<TextBox>("HistoryBox");
            box?.Focus();
            box?.SelectAll();
        });

        // Handled on the way down, because the command box would otherwise take
        // the key first and type nothing.
        AddHandler(KeyDownEvent, OnConsoleShortcut, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnNoticesEscape, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Escape closes the notices list wherever the keyboard is, because the list
    /// sits over the window. The keyboard goes back to the item that opened it.
    /// </summary>
    private void OnNoticesEscape(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (ViewModel is not { Notices.IsOpen: true } vm) return;

        e.Handled = true;
        vm.Notices.CloseListCommand.Execute(null);
        this.FindControl<Button>("NoticesButton")?.Focus();
    }

    /// <summary>
    /// A click anywhere but the list or its item closes the list. The click is
    /// not consumed: it still reaches the control it was aimed at.
    /// </summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (ViewModel is not { Notices.IsOpen: true } vm) return;
        if (InsideNotices(e.Source)) return;

        vm.Notices.CloseListCommand.Execute(null);
    }

    private bool InsideNotices(object? source)
    {
        Border? panel = this.FindControl<Border>("NoticesPanel");
        Button? item = this.FindControl<Button>("NoticesButton");

        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (ReferenceEquals(visual, panel) || ReferenceEquals(visual, item)) return true;
        }

        return false;
    }

    /// <summary>
    /// Gives the keyboard to the first button of the newest notice, so Tab walks
    /// the entries instead of the window behind them.
    /// </summary>
    private void FocusFirstNotice() => Dispatcher.UIThread.Post(() =>
    {
        Button? first = this.FindControl<ItemsControl>("NoticesItems")
            ?.GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(button => button.IsEffectivelyVisible);

        (first ?? this.FindControl<Button>("NoticesButton"))?.Focus();
    }, DispatcherPriority.Input);

    /// <summary>
    /// Ctrl+F opens the find bar, Ctrl+R the history search. The window handles
    /// them on the way down; the command box asks the same method as it bubbles,
    /// so a key event posted straight at the box still reaches the bar.
    /// </summary>
    private void OnConsoleShortcut(object? sender, KeyEventArgs e)
    {
        if (TryConsoleShortcut(e)) e.Handled = true;
    }

    /// <summary>
    /// True when the key was one of the console's own. Any combination that
    /// includes Ctrl works, so Ctrl+Shift+R is not a key that does nothing.
    /// </summary>
    private bool TryConsoleShortcut(KeyEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return false;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return false;
        if (ViewModel is not { } vm) return false;

        switch (e.Key)
        {
            case Key.F:
                if (!vm.Console.IsFindOpen) vm.Console.ToggleFindCommand.Execute(null);
                else this.FindControl<TextBox>("FindBox")?.Focus();
                return true;

            case Key.R:
                if (!vm.Console.IsHistoryOpen) vm.Console.ToggleHistorySearchCommand.Execute(null);
                else this.FindControl<TextBox>("HistoryBox")?.Focus();
                return true;

            default:
                return false;
        }
    }

    /// <summary>Enter finds the next match, Shift+Enter the previous, Escape closes.</summary>
    private void OnFindBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) vm.Console.FindPreviousCommand.Execute(null);
                else vm.Console.FindNextCommand.Execute(null);
                break;

            case Key.Escape:
                e.Handled = true;
                vm.Console.CloseFindCommand.Execute(null);
                break;
        }
    }

    /// <summary>Up and Down move the match, Enter fills the command line, Escape closes.</summary>
    private void OnHistoryBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        switch (e.Key)
        {
            case Key.Down:
                e.Handled = true;
                vm.Console.MoveHistorySelectionCommand.Execute(1);
                break;

            case Key.Up:
                e.Handled = true;
                vm.Console.MoveHistorySelectionCommand.Execute(-1);
                break;

            case Key.Enter:
                e.Handled = true;
                vm.Console.ApplyHistoryEntryCommand.Execute(null);
                this.FindControl<TextBox>("CommandBox")?.Focus();
                break;

            case Key.Escape:
                e.Handled = true;
                vm.Console.CloseHistorySearchCommand.Execute(null);
                break;
        }
    }

    /// <summary>
    /// Offers the station and port a console line names. The menu lists every
    /// token in the line with its name in the item, and says so in its first
    /// entry: this Avalonia has no hit test that turns a pointer position into
    /// a character, so the menu is the line, not the word under the pointer.
    /// The tooltip on the output says the same thing before the click.
    /// </summary>
    private void OnConsoleOutputPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;

        if ((e.Source as Control)?.DataContext is not ConsoleLine line) return;

        var tokens = ConsoleTokens.Find(line.Text);
        if (tokens.Count == 0) return;

        var menu = new ContextMenu
        {
            // A disabled first line names what the menu is: reading it is
            // cheaper than learning it from a click that opened the wrong port.
            Items = { new MenuItem { Header = "In this line:", IsEnabled = false } },
        };

        foreach (var token in tokens)
        {
            bool isCall = token.Kind == ConsoleTokenKind.Call;
            string call = token.Text;
            int port = token.Number;

            var item = new MenuItem
            {
                Header = isCall ? $"Station: {call}" : $"Port {port} details",
            };

            item.Click += (_, _) =>
            {
                if (isCall) vm.ShowStationFromConsole(call);
                else vm.ShowPortFromConsole(port);
            };

            menu.Items.Add(item);
        }

        menu.Open(this);
        e.Handled = true;
    }

    /// <summary>
    /// Sorts the visible table when a column heading is clicked. The grids do no
    /// sorting of their own: a grid's sort is lost the next time the rows are
    /// replaced, and on a live node that is every few seconds.
    /// </summary>
    private void OnTableSorting(object? sender, DataGridColumnEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        string? header = e.Column?.Header?.ToString();
        if (string.IsNullOrEmpty(header)) return;

        vm.State.SortTableCommand.Execute(header);
        e.Handled = true;
    }

    /// <summary>Copies the node check as one block, for a sysop asking for help.</summary>
    private void OnCopyNodeReport(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        CopyText(vm.CheckReportText());
        vm.AppendLine(ConsoleLineKind.Info, "Node check report copied to the clipboard.");
    }

    private void CopyText(string text)
    {
        try
        {
            TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            ViewModel?.AppendLine(ConsoleLineKind.Error, $"Could not copy: {ex.Message}");
        }
    }

    /// <summary>Asks where to write a table. Null means cancelled.</summary>
    private async Task<string?> PickTableSavePathAsync(string suggestedName, string what)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = $"Save {what}",
                SuggestedFileName = suggestedName,
                FileTypeChoices =
                [
                    new FilePickerFileType("CSV files") { Patterns = ["*.csv"] },
                ],
            });

            return file?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            ViewModel?.AppendLine(ConsoleLineKind.Error, $"Could not open the file picker: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// One licence lookup for the station panel. It is the only path here that
    /// can reach the network, and only when the node's own settings allow it.
    /// </summary>
    private static async Task<QSPacket.Core.Licensing.LicenseRecord?> LookupLicenceAsync(
        MainWindowViewModel vm, string call)
    {
        if (vm.Licenses is null)
        {
            vm.AppendLine(ConsoleLineKind.Warning, "No licence database is loaded.");
            return null;
        }

        try
        {
            var result = await vm.Licenses.LookupAsync(call);

            if (!result.Found)
            {
                vm.AppendLine(ConsoleLineKind.Info, $"No licence record for {call}.");
                return null;
            }

            return result.Record;
        }
        catch (Exception ex)
        {
            vm.AppendLine(ConsoleLineKind.Error, $"Licence lookup failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Opens the mailbox on a message to a call, and sends nothing.</summary>
    private void StartMailTo(MainWindowViewModel vm, string call)
    {
        ShowMailbox(vm);

        if (_bbs?.DataContext is not BbsWindowViewModel bbs) return;

        bbs.StartCompose();
        bbs.ComposeTo = call;
    }

    /// <summary>Asks where to write the monitor trace. Null means cancelled.</summary>
    private async Task<string?> PickMonitorSavePathAsync(string suggestedName)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save monitor trace",
                SuggestedFileName = suggestedName,
                FileTypeChoices =
                [
                    new FilePickerFileType("Log files") { Patterns = ["*.log", "*.txt"] },
                ],
            });

            return file?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            ViewModel?.AppendLine(ConsoleLineKind.Error, $"Could not open the file picker: {ex.Message}");
            return null;
        }
    }

    public void ScrollMonitorToEnd()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var output = this.FindControl<ListBox>("MonitorOutput");
            if (output?.ItemsSource is IReadOnlyList<MonitorLine> { Count: > 0 } lines)
                output.ScrollIntoView(lines[^1]);
        }, DispatcherPriority.Background);
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    // ------------------------------------------------------------ the shell

    /// <summary>The view model whose layout is already applied. The data context can
    /// be set twice, and a second subscription would save the layout twice.</summary>
    private MainWindowViewModel? _shellHooked;

    /// <summary>
    /// Applies the saved layout once. The workspace is a selection on the view
    /// model, so nothing here has to be rebuilt when the sysop moves between
    /// pages: the one node runtime and the one console stay where they are.
    /// </summary>
    private void HookShell(MainWindowViewModel vm)
    {
        if (ReferenceEquals(_shellHooked, vm)) return;

        _shellHooked = vm;

        vm.LoadShell();

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsPaletteOpen) && vm.IsPaletteOpen)
                FocusPaletteBox();

            // An open list takes the keyboard, or Tab would walk the window
            // behind it. Escape gives the keyboard back to the item.
            if (e.PropertyName == nameof(NoticesViewModel.IsOpen))
            {
                if (vm.Notices.IsOpen) FocusFirstNotice();
            }

            // Coming back to the console, or to another tab, keeps the line it
            // was left at. Only a console that was following the tail goes to
            // the newest line.
            if (e.PropertyName is nameof(MainWindowViewModel.IsConsoleWorkspace)
                or nameof(MainWindowViewModel.SelectedTerminal))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    HookConsoleScroll();

                    // Coming back to a console that was scrolled up puts the
                    // page where it was left. The tail follows itself.
                    if (!ConsoleIsOnScreen(vm)) return;

                    if (vm.Console.IsFollowingNewest) ScrollConsoleToLast();
                    else if (_consoleScroll is not null)
                        _consoleScroll.Offset = new Vector(_consoleScroll.Offset.X, _consoleOffset);
                }, DispatcherPriority.Background);
            }
        };
    }

    private void FocusPaletteBox() =>
        Dispatcher.UIThread.Post(() => PaletteBox.Focus(), DispatcherPriority.Input);

    private async void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        switch (e.Key)
        {
            case Key.Escape:
                vm.ClosePaletteCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Enter:
                await vm.RunPaletteItemAsync(vm.PaletteSelection);
                e.Handled = true;
                break;

            case Key.Down:
                vm.MovePaletteSelection(1);
                e.Handled = true;
                break;

            case Key.Up:
                vm.MovePaletteSelection(-1);
                e.Handled = true;
                break;
        }
    }

    private async void OnPaletteDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        await vm.RunPaletteItemAsync(vm.PaletteSelection);
    }

    // ------------------------------------------------------------- keyboard

    /// <summary>
    /// Console key handling: Enter sends, Up and Down recall history, Tab
    /// completes. These are the keys a sysop reaches for without thinking, so
    /// they need to work the way every other node console works.
    /// </summary>
    private void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = ViewModel;
        if (vm is null) return;

        // The window handles these on the way down. Asking again here means a
        // key event that never made that trip still opens the bar.
        if (TryConsoleShortcut(e))
        {
            e.Handled = true;
            return;
        }

        // A waiting assistant action owns Enter and Escape until it is answered,
        // so a decision cannot be made by accident.
        if (vm.HasPendingAction)
        {
            switch (e.Key)
            {
                case Key.Enter:
                    e.Handled = true;
                    _ = vm.ConfirmPendingActionCommand.ExecuteAsync(null);
                    return;

                case Key.Escape:
                    e.Handled = true;
                    vm.CancelPendingActionCommand.Execute(null);
                    return;
            }
        }

        // History and completion belong to the console's command line. In a
        // session tab they would fill the box with node commands.
        bool console = vm.SelectedTerminal is null or { IsConsole: true };

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                if (vm.IsAssistantBusy) return;
                _ = vm.SendCommandCoreAsync();
                break;

            case Key.Up when console:
                e.Handled = true;
                vm.RecallHistory(-1);
                break;

            case Key.Down when console:
                e.Handled = true;
                vm.RecallHistory(1);
                break;

            case Key.Tab when console:
                e.Handled = true;
                vm.CompleteCommand();
                break;
        }
    }

    /// <summary>Escape cancels a waiting action while the bar itself has focus.</summary>
    private void OnAssistantBarKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = ViewModel;
        if (vm is null || e.Source is Button) return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            vm.CancelPendingActionCommand.Execute(null);
        }
    }

    // -------------------------------------------------------------- windows

    /// <summary>Opens the window the view model asked for.</summary>
    public void ShowRequestedWindow(string which)
    {
        var vm = ViewModel;
        if (vm is null) return;

        // A URL is opened where it is asked for, not switched to as a screen.
        if (which.StartsWith("url:", StringComparison.Ordinal))
        {
            OpenInBrowser(which["url:".Length..]);
            return;
        }

        // Setup on one section: the menu bar names the setting, and the window
        // opens with that tab in front.
        if (which.StartsWith("setup:", StringComparison.Ordinal))
        {
            string rest = which["setup:".Length..];

            ShowSetup(vm);

            // A section alone, or a section and one field: the palette names the
            // field when a sysop searched for a setting rather than a page.
            int colon = rest.LastIndexOf(':');

            if (colon < 0) _setup?.ShowSection(rest);
            else _setup?.ShowSetting(rest[..colon], rest[(colon + 1)..]);

            return;
        }

        switch (which)
        {
            case "wizard":
                ShowWizard(vm);
                break;
            case "setup":
                ShowSetup(vm);
                break;
            case "applications":
                ShowApplications(vm);
                break;
            case "bbs":
                ShowMailbox(vm);
                break;
            case "about":
                ShowAbout();
                break;
            case "log":
                ShowLog(vm);
                break;
            case "forwarding":
                ShowForwarding(vm);
                break;
            case "topology":
                ShowTopology(vm);
                break;
            case "users":
                ShowUsers(vm);
                break;
            case "map":
                ShowMap(vm);
                break;
            case "statistics":
                ShowStatistics(vm);
                break;
        }
    }

    private void ShowWizard(MainWindowViewModel vm)
    {
        // Reuse the existing window rather than stacking copies.
        if (_wizard is { IsVisible: true })
        {
            _wizard.Activate();
            return;
        }

        try
        {
            _wizard = new SetupWizardWindow { DataContext = new SetupWizardViewModel(vm) };
            _wizard.Closed += (_, _) => _wizard = null;
            _wizard.Show(this);
        }
        catch (Exception ex)
        {
            // A window that will not open must say why, rather than leaving the
            // menu item looking like it did nothing.
            _wizard = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the setup wizard: {ex.Message}");
        }
    }

    /// <summary>
    /// Opens Setup on a named tab. Called from the Applications window when a
    /// panel depends on a setting that lives in Setup.
    /// </summary>
    public void OpenSetupTab(string section)
    {
        ShowSetup(DataContext as MainWindowViewModel ?? new MainWindowViewModel());
        _setup?.ShowSection(section);
    }

    /// <summary>
    /// Opens an address in the sysop's own browser. A machine with no browser
    /// registered cannot open one, and that must not take the window down.
    /// </summary>
    private static void OpenInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Nothing else to do: the address is shown in Setup if it is needed.
        }
    }

    private void ShowSetup(MainWindowViewModel vm)
    {
        if (_setup is { IsVisible: true })
        {
            _setup.Activate();
            return;
        }

        try
        {
            var setup = new SetupMenuViewModel(vm)
            {
                // The page's Open button uses the node's own browser opening,
                // so there is one way to reach a web address in this program.
                OpenUrl = url => vm.OpenWebPage(url),
            };

            _setup = new SetupMenuWindow { DataContext = setup };
            _setup.Closed += (_, _) =>
            {
                // Stop the live VARA updates with the window that shows them.
                setup.Close();
                _setup = null;
            };
            _setup.Show(this);
        }
        catch (Exception ex)
        {
            _setup = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open setup: {ex.Message}");
        }
    }

    private void ShowApplications(MainWindowViewModel vm)
    {
        if (_applications is { IsVisible: true })
        {
            _applications.Activate();
            return;
        }

        try
        {
            _applications = new ApplicationsWindow { DataContext = new ApplicationsViewModel(vm) };
            _applications.Closed += (_, _) => _applications = null;
            _applications.Show(this);
        }
        catch (Exception ex)
        {
            _applications = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open applications: {ex.Message}");
        }
    }

    private BbsWindow? _bbs;

    private void ShowMailbox(MainWindowViewModel vm)
    {
        // The window edits the running store, so the mailbox has to be up.
        if (vm.BbsStore is not { } store)
        {
            vm.AppendLine(ConsoleLineKind.Warning, "The mailbox is not running, so there is no mail to show.");
            return;
        }

        if (_bbs is { IsVisible: true })
        {
            _bbs.Activate();
            return;
        }

        try
        {
            string boardCall = vm.Config.Applications
                .FirstOrDefault(a => a.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase))
                ?.Callsign ?? vm.Config.NodeCall;

            // Expiry numbers are settings, so they come from the config and go
            // back through the same save path Setup uses. The mailbox only
            // decides what the sysop sees; the file stays the truth.
            var housekeeping = new MailHousekeepingSettings { Days = vm.Config.MailExpiryDays };
            foreach (var area in vm.Config.AreaExpiries)
                housekeeping.SetAreaDays(area.Area, area.Days);

            var mailbox = new BbsWindowViewModel(store, boardCall, housekeeping, async updated =>
            {
                vm.Config.MailExpiryDays = updated.Days;
                vm.Config.AreaExpiries = updated.AreaDays
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => new AreaExpiryConfig { Area = pair.Key, Days = pair.Value })
                    .ToList();
                await vm.SaveConfigAsync();
            }, isPeerHeld: vm.IsForwardPeerHeld, isOwed: vm.IsMessageStillOwed);

            _bbs = new BbsWindow
            {
                DataContext = mailbox,
                MailListWidth = vm.Layout.MailListWidth,
                WidthRecorded = vm.RecordMailListWidth,
            };
            mailbox.ConfirmAsync = request =>
                ConfirmDialog.ShowAsync(_bbs, request.Title, request.Message, request.ConfirmLabel);
            _bbs.Closed += (_, _) => _bbs = null;
            _bbs.Show(this);
        }
        catch (Exception ex)
        {
            _bbs = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the mailbox: {ex.Message}");
        }
    }

    private void ShowAbout()
    {
        if (_about is { IsVisible: true })
        {
            _about.Activate();
            return;
        }

        try
        {
            _about = new AboutWindow();
            _about.Closed += (_, _) => _about = null;
            _about.Show(this);
        }
        catch
        {
            _about = null;
        }
    }

    /// <summary>
    /// Reloads the configuration, but shows what changed in the file first. A
    /// file edited by hand, or by another program, can change settings nobody
    /// looked at, so the reload can still be cancelled here.
    /// </summary>
    private async void OnReloadClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        string changes = vm.DescribePendingChanges();

        if (changes.Length > 0 &&
            !await ConfirmDialog.ShowAsync(this,
                "The configuration file changed",
                changes + "\n\nApply these changes to the running node?",
                "Reload"))
            return;

        await vm.ReloadConfigAsync();
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Writes the console to a file the sysop chooses. The console is capped in
    /// memory and lost on exit, and a fault report is worth more with the log
    /// that led up to it.
    /// </summary>
    private async void OnSaveConsoleClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save console log",
                SuggestedFileName = $"qspacket-console-{DateTime.Now:yyyyMMdd-HHmm}.log",
                FileTypeChoices =
                [
                    new FilePickerFileType("Log files") { Patterns = ["*.log", "*.txt"] },
                ],
            });

            if (file is null) return;

            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(vm.OutputText);

            vm.AppendLine(ConsoleLineKind.Info, $"Console log saved to {file.Path.LocalPath}");
        }
        catch (Exception ex)
        {
            vm.AppendLine(ConsoleLineKind.Error, $"Could not save the console log: {ex.Message}");
        }
    }

    /// <summary>Writes the node's own files to one zip the sysop chooses.</summary>
    private async void OnBackUpDataClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Back up node data",
                SuggestedFileName = $"qspacket-backup-{DateTime.Now:yyyyMMdd-HHmm}.zip",
                DefaultExtension = "zip",
                FileTypeChoices =
                [
                    new FilePickerFileType("Zip archives") { Patterns = ["*.zip"] },
                ],
            });

            if (file?.TryGetLocalPath() is not { } path) return;

            vm.BackUpData(path);
        }
        catch (Exception ex)
        {
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open the file picker: {ex.Message}");
        }
    }

    /// <summary>Puts a backup back and tells the sysop to reload the configuration.</summary>
    private async void OnRestoreDataClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Restore node data",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Zip archives") { Patterns = ["*.zip"] },
                ],
            });

            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;

            bool confirmed = await ConfirmDialog.ShowAsync(
                this,
                "Restore this backup?",
                "The configuration, the mailbox and the licence cache are replaced by the " +
                "files in the backup. The node stops first, and anything not in the backup is lost.",
                "Restore");

            if (!confirmed) return;

            await vm.RestoreDataAsync(path);
        }
        catch (Exception ex)
        {
            vm.AppendLine(ConsoleLineKind.Error, $"Could not restore the backup: {ex.Message}");
        }
    }

    /// <summary>
    /// Keeps the console scrolled to the newest line, unless the sysop paused it
    /// to read: a paused console must stay where it was put.
    /// </summary>
    public void ScrollConsoleToEnd()
    {
        if (ViewModel?.Console.IsConsolePaused == true) return;

        ScrollConsoleToLast();
    }

    /// <summary>
    /// A new console line. At the bottom the view follows it; scrolled up it
    /// stays where it is and the model counts the rows that are waiting.
    /// </summary>
    private void OnConsoleLinesChanged(MainWindowViewModel vm)
    {
        HookConsoleScroll();

        // Pause is the sysop saying "do not move": the lines are counted for
        // the tail control, and nothing scrolls.
        if (vm.Console.IsConsolePaused) return;

        if (vm.Console.IsFollowingNewest) ScrollConsoleToLast();
    }

    private ScrollViewer? _consoleScroll;

    /// <summary>The pane offset the console was left at, while it is off screen.</summary>
    private double _consoleOffset;

    /// <summary>True when the console's own output is the pane on screen.</summary>
    private bool ConsoleIsOnScreen(MainWindowViewModel vm) =>
        vm.IsConsoleWorkspace && vm.SelectedTerminal is { IsConsole: true };

    /// <summary>
    /// Watches the console's own scroll viewer, inside the output pane. The
    /// pane is the position the sysop scrolls, and the position is the only
    /// record of whether the tail is on screen, so the view reads it rather
    /// than deciding from a click.
    /// </summary>
    private void HookConsoleScroll()
    {
        var output = this.FindControl<ListBox>("ConsoleOutput");

        var scroll = output is null
            ? null
            : output.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

        if (scroll is null || ReferenceEquals(scroll, _consoleScroll)) return;

        if (_consoleScroll is not null) _consoleScroll.ScrollChanged -= OnConsoleScrollChanged;

        _consoleScroll = scroll;
        scroll.ScrollChanged += OnConsoleScrollChanged;
    }

    private void OnConsoleScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (ViewModel is not MainWindowViewModel vm || _consoleScroll is null) return;

        // The page is shared by the three workspaces. Only a console on screen
        // says anything about where the console was left.
        if (!ConsoleIsOnScreen(vm)) return;

        double fromBottom = _consoleScroll.Extent.Height
                            - _consoleScroll.Viewport.Height
                            - _consoleScroll.Offset.Y;

        _consoleOffset = _consoleScroll.Offset.Y;

        if (fromBottom <= 24) vm.Console.NoteAtBottom();
        else vm.Console.IsFollowingNewest = false;
    }

    /// <summary>
    /// Scrolls to the newest line. Deferred to the UI thread's next pass, because
    /// the item has to be laid out before there is anything to scroll to.
    /// </summary>
    private void ScrollConsoleToLast()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var output = this.FindControl<ListBox>("ConsoleOutput");
            if (output?.ItemsSource is IReadOnlyList<ConsoleLine> { Count: > 0 } lines)
                output.ScrollIntoView(lines[^1]);
        }, DispatcherPriority.Background);
    }

    /// <summary>Brings a found line into view. The line may have gone since the count.</summary>
    private void ScrollConsoleToLine(int index)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var output = this.FindControl<ListBox>("ConsoleOutput");
            if (output?.ItemsSource is not IReadOnlyList<ConsoleLine> lines) return;
            if (index < 0 || index >= lines.Count) return;

            output.ScrollIntoView(lines[index]);
        }, DispatcherPriority.Background);
    }
}
