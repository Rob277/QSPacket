using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.Converters;
using QSPacket.App.Services;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Renders the shell to PNG for a visual review.
/// <para>
/// The pictures land in <c>docs/ui-redesign/captures/</c>, where a reviewer can
/// open them without a running node. They are layout with two made-up port rows,
/// never a claim about a live node.
/// </para>
/// <para>
/// Joins the exclusive collection: a second headless Avalonia session in the
/// same run throws on its first frame, which is the suite hanging by another name.
/// </para>
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
[Trait("Category", "Captures")]
public sealed class CaptureTests
{
    /// <summary>
    /// A picture with fewer colours than this is a blank frame. A real window
    /// at the design size has hundreds; the blank renders seen when the suite
    /// ran this test in parallel had one.
    /// </summary>
    private const int MinimumColours = 24;

    private const double BaseWidth = 1200;
    private const double BaseHeight = 780;

    [Fact]
    public Task CaptureTheShell() => RunUi(() =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        MainWindowViewModel.ConfigPathOverride =
            Path.Combine(Path.GetTempPath(), "qspacket-capture-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        FillSamplePorts(vm);

        // 100%: the design size.
        Shot(window, folder, "dashboard-1200x780");
        vm.ShowConsoleCommand.Execute(null);
        Shot(window, folder, "console-1200x780");
        vm.ShowNetworkCommand.Execute(null);
        Shot(window, folder, "network-1200x780");

        // The sidebar with Console selected and nothing focused: the selection
        // bar, next to the healthy markers on the same screen. Taken before the
        // focus shot, because focus stays until something else takes it.
        vm.ShowConsoleCommand.Execute(null);
        Settle(window);
        Shot(window, folder, "sidebar-console-default");

        // Keyboard focus, so the focus ring and the field edge can be checked.
        TextBox focused = window.GetVisualDescendants().OfType<TextBox>()
            .First(box => box.IsEffectivelyVisible);
        Assert.True(focused.Focus(NavigationMethod.Tab), "the command box did not take focus");
        Settle(window);
        Assert.True(focused.IsFocused, "the command box does not report focus");
        Shot(window, folder, "focus-default");

        // Every preset's Dashboard, in one row: the fastest way to see whether a
        // theme answers every token or falls back to a dark shade.
        foreach (var preset in ThemePresets.All)
        {
            ApplyTheme(preset.Name);
            vm.ShowDashboardCommand.Execute(null);
            Shot(window, folder, "dashboard-preset-" + preset.Name.ToLowerInvariant());
        }

        // Paper: the same two, because a light page is where a lifted shade
        // and a focus ring are easiest to get wrong.
        ApplyTheme("Paper");
        vm.ShowConsoleCommand.Execute(null);
        Settle(window);
        Shot(window, folder, "sidebar-console-paper");
        window.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible)
            .Focus(NavigationMethod.Tab);
        Settle(window);
        Shot(window, folder, "focus-paper");

        // A gateway that answers, and an HF half that failed: the Services card
        // and its Attention row in one picture, for a check by eye.
        ApplyTheme("Default");
        vm.Config.WinlinkRmsEnabled = true;
        vm.Config.ArdopEnabled = true;
        vm.Config.ArdopCallsign = "W1ABC-7";
        vm.RmsStatus = "running";
        vm.HfState = "Failed: ARDOPCALL is empty.";
        vm.RefreshServices(force: true);
        vm.ShowDashboardCommand.Execute(null);
        vm.RefreshDashboard();
        Shot(window, folder, "dashboard-services-failure");

        // Off the fixture, so the later pictures show a quiet node again.
        vm.HfState = "Off";
        vm.RmsStatus = "stopped";
        vm.Config.ArdopEnabled = false;
        vm.Config.ArdopCallsign = "";
        vm.Config.WinlinkRmsEnabled = false;
        vm.RefreshServices(force: true);
        vm.RefreshDashboard();
        Settle(window);

        // 150%: the minimum window is the design size times the text size.
        for (int step = 0; step < 10 && vm.UiScale < 1.5; step++) vm.ZoomInCommand.Execute(null);

        window.Width = vm.MinWindowWidth;
        window.Height = vm.MinWindowHeight;
        Settle(window);

        vm.ShowDashboardCommand.Execute(null);
        Shot(window, folder, "dashboard-150pct");
        vm.ShowConsoleCommand.Execute(null);
        Shot(window, folder, "console-150pct");
        vm.ShowNetworkCommand.Execute(null);
        Shot(window, folder, "network-150pct");

        window.Close();
        vm.DisposeAsync().AsTask().Wait();
        MainWindowViewModel.ConfigPathOverride = null;

        return Task.CompletedTask;
    });

    /// <summary>
    /// The two states a node can really be in before it runs: not configured,
    /// and configured with no ports.
    /// <para>
    /// Both are built by the real start path, not by setting a flag: the first
    /// has no configuration file, the second has a call sign and no port.
    /// </para>
    /// </summary>
    [Fact]
    public Task CaptureDashboardStates() => RunUi(async () =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        foreach (var (name, config) in new (string Name, QspacketConfig Config)[]
        {
            ("not-configured", new QspacketConfig()),
            ("no-ports", new QspacketConfig
            {
                NodeCall = "W1ABC-7", NodeAlias = "GREEN HILL", Locator = "FN42AA",
            }),
        })
        {
            string dir = Path.Combine(Path.GetTempPath(), "qspacket-capture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);

            string path = Path.Combine(dir, "qspacket.cfg");
            File.WriteAllText(path, new ConfigParser().Serialize(config));

            await using var vm = new MainWindowViewModel { ConfigPath = path };
            await vm.StartAsync();

            vm.ShowDashboardCommand.Execute(null);
            vm.RefreshDashboard();

            var window = new MainWindow
            {
                DataContext = vm,
                Width = vm.StartWindowWidth,
                Height = vm.StartWindowHeight,
            };

            window.Show();
            Shot(window, folder, "dashboard-" + name);
            window.Close();
        }
    });

    /// <summary>
    /// A busy node and a small screen: eight ports at the design size, four
    /// faults so Attention overflows, a safe-mode run, a node that is not
    /// running, and the same Dashboard at 820 wide, where Attention stacks.
    /// </summary>
    [Fact]
    public Task CaptureCrowdedAndNarrowDashboards() => RunUi(async () =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        // Eight ports, four of them failed, so the compact port rows and the
        // "and N more" line are both in the picture.
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        await using (var vm = new MainWindowViewModel { ConfigPath = Path.Combine(dir, "qspacket.cfg") })
        {
            vm.State.NodeCall = "W1ABC-7";
            vm.State.NodeAlias = "GREEN HILL";
            vm.State.Locator = "FN42AA";

            for (int n = 1; n <= 8; n++)
            {
                bool down = n <= 4;
                vm.State.Ports.Add(new PortRow(
                    n, n <= 5 ? "VHF" : "HF", "Dire Wolf", "AX.25",
                    down ? "DOWN" : "UP",
                    down ? "audio device not found" : "1200 baud",
                    0, n * 111, n * 47, 0, 0, 0, []));
            }

            vm.ShowDashboardCommand.Execute(null);
            vm.RefreshDashboard();

            var window = new MainWindow
            {
                DataContext = vm,
                Width = vm.StartWindowWidth,
                Height = 1100,
            };

            window.Show();
            Shot(window, folder, "dashboard-eight-ports");

            // 820 wide: below 900, so Attention goes under the node card.
            window.MinWidth = 700;
            window.Width = 820;
            Settle(window);
            Shot(window, folder, "dashboard-narrow");

            // The minimum window at 150% text, still with eight ports: the case
            // a small screen at 150% really produces.
            for (int step = 0; step < 10 && vm.UiScale < 1.5; step++) vm.ZoomInCommand.Execute(null);

            window.MinWidth = vm.MinWindowWidth;
            window.Width = vm.MinWindowWidth;
            window.Height = 1200;
            Settle(window);
            Shot(window, folder, "dashboard-eight-ports-150pct");

            window.Close();
        }

        // A safe-mode run: the marker the last run left, and a real start.
        string safeDir = Path.Combine(Path.GetTempPath(), "qspacket-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(safeDir);
        string safePath = Path.Combine(safeDir, "qspacket.cfg");
        File.WriteAllText(safePath, new ConfigParser().Serialize(new QspacketConfig
        {
            NodeCall = "W1ABC-7", NodeAlias = "GREEN HILL", Locator = "FN42AA",
        }));
        SafeModeMarker.Set(safeDir);

        await using (var vm = new MainWindowViewModel { ConfigPath = safePath })
        {
            await vm.StartAsync();
            vm.ShowDashboardCommand.Execute(null);
            vm.RefreshDashboard();

            var window = new MainWindow
            {
                DataContext = vm,
                Width = vm.StartWindowWidth,
                Height = vm.StartWindowHeight,
            };

            window.Show();
            Shot(window, folder, "dashboard-safe-mode");
            window.Close();
        }

    });

    /// <summary>
    /// The Console with a line nobody has read: a badge on the sidebar item, an
    /// unread session tab, and the control back to the newest line after the
    /// sysop scrolled up.
    /// </summary>
    [Fact]
    public Task CaptureConsoleUnread() => RunUi(() =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        MainWindowViewModel.ConfigPathOverride =
            Path.Combine(Path.GetTempPath(), "qspacket-capture-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);
        FillSamplePorts(vm);

        // A session tab with two lines nobody has read. It is not selected, so
        // the tab carries its dot and the Console item carries the count.
        var tab = new TerminalTabViewModel(2, "W1ABC-7", isConsole: false)
        {
            State = TerminalState.Connected,
            IsConnected = true,
            RemoteCall = "W1ABC-7",
            PortLabel = "1 VHF",
            Application = "BBS",
        };

        tab.Append("*** Connected to W1ABC-7 on 1 VHF ***\n");
        tab.Append("Hello from the BBS. You have 2 messages.\n");
        vm.Terminals.Add(tab);

        vm.ShowConsoleCommand.Execute(null);
        vm.SelectedTerminal = vm.Terminals[0];
        Settle(window);

        for (int i = 0; i < 60; i++) vm.AppendLine(ConsoleLineKind.Info, $"link check line {i}");
        Settle(window);

        // Scrolled up, as a sysop would: the next three lines wait behind the
        // tail control. The position is set on the output pane, not on a flag,
        // so the picture is the state the view really produces.
        var output = window.FindControl<ListBox>("ConsoleOutput");
        Assert.NotNull(output);

        var root = output!.GetVisualDescendants().OfType<ScrollViewer>().First();

        root.Offset = new Avalonia.Vector(0, 0);
        Settle(window);

        Assert.False(
            vm.Console.IsFollowingNewest,
            $"the console did not notice the scroll: offset {root.Offset.Y:0.#}, extent {root.Extent.Height:0.#}, viewport {root.Viewport.Height:0.#}");

        for (int i = 0; i < 3; i++) vm.AppendLine(ConsoleLineKind.Info, $"new line {i}");
        Settle(window);

        Assert.True(
            vm.Console.HasNewLines,
            $"the three waiting lines are not behind the tail control: following {vm.Console.IsFollowingNewest}, count {vm.Console.NewLineCount}");

        Shot(window, folder, "console-unread");

        window.Close();
        vm.DisposeAsync().AsTask().Wait();
        MainWindowViewModel.ConfigPathOverride = null;

        return Task.CompletedTask;
    });

    /// <summary>
    /// The selected surfaces next to a healthy marker, in the three presets
    /// where the accent tint is most likely to be confused with one.
    /// <para>
    /// A selected tab, an active segment and a healthy dot are three different
    /// facts in three different tints. This picture puts them on one screen so
    /// a reviewer can see whether they stay apart by eye.
    /// </para>
    /// </summary>
    [Fact]
    public Task CaptureSelectionNextToAHealthyMarker() => RunUi(() =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        foreach (string preset in new[] { "Default", "Night", "Paper" })
        {
            ApplyTheme(preset);

            var body = new StackPanel { Spacing = 18, Margin = new Avalonia.Thickness(24) };

            body.Children.Add(Caption("pageTitle", "Selected surfaces against a healthy marker"));
            body.Children.Add(Caption("sectionHeading", "SERVICES"));

            // The lines come from the builder the card uses, and the marker
            // from the converters it binds to, so the picture cannot show a
            // state the window would not draw.
            foreach (ServiceLine line in ServiceLines.Build(new ServiceReadings(true, "running", true, "starting")))
                body.Children.Add(ServiceRow(line.Name, line));

            ServiceLine failed = ServiceLines.Build(
                new ServiceReadings(false, "", true, "Failed: ARDOPCALL is empty."))[0];

            // The name is a label here; the state, word and marker are real.
            body.Children.Add(ServiceRow("Mailbox", failed));

            body.Children.Add(Caption("sectionHeading", "TABS"));
            body.Children.Add(Tabs());

            body.Children.Add(Caption("sectionHeading", "SECTIONS"));
            body.Children.Add(Segments());

            var window = new Window
            {
                Content = body,
                Width = 560,
                Height = 460,
                Background = Token("AppBackground"),
            };

            window.Show();
            Shot(window, folder, "selection-" + preset.ToLowerInvariant());
            window.Close();
        }

        ApplyTheme("Default");
        return Task.CompletedTask;
    });

    private static TextBlock Caption(string style, string text)
    {
        var block = new TextBlock { Text = text, Foreground = Token("MutedText") };
        block.Classes.Add(style);
        return block;
    }

    /// <summary>One service line, drawn the way the Services card draws it.</summary>
    private static StackPanel ServiceRow(string name, ServiceLine service)
    {
        var marker = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = (Avalonia.CornerRadius)new MarkerShapeConverter()
                .Convert(service.Lamp, typeof(Avalonia.CornerRadius), null, System.Globalization.CultureInfo.InvariantCulture)!,
            Background = (Avalonia.Media.IBrush)new StateFillConverter()
                .Convert(service.Lamp, typeof(Avalonia.Media.IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!,
            BorderBrush = (Avalonia.Media.IBrush)new StateBrushConverter()
                .Convert(service.Lamp, typeof(Avalonia.Media.IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!,
            BorderThickness = new Avalonia.Thickness(1.5),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };

        var line = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(marker);
        line.Children.Add(new TextBlock { Text = name, Foreground = Token("MainText"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        line.Children.Add(new TextBlock { Text = service.StateWord, Foreground = Token("MutedText"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });

        return line;
    }

    /// <summary>A real tab strip, with the middle tab selected.</summary>
    private static TabControl Tabs() =>
        new()
        {
            ItemsSource = new[] { "Session", "Monitor", "Node" },
            SelectedIndex = 1,
            // The header row only: the page under the tabs is not the subject,
            // and a second copy of the word would confuse the picture.
            Height = 44,
            Background = Avalonia.Media.Brushes.Transparent,
            ContentTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((_, _) => new Border()),
        };

    /// <summary>One active segment among quiet ones.</summary>
    private static WrapPanel Segments()
    {
        var row = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };

        (string Label, string? State)[] segments =
        [
            ("Nodes", null),
            ("Routes 12", "active"),
            ("Links", null),
        ];

        foreach (var (label, state) in segments)
        {
            var button = new Button { Content = label };
            button.Classes.Add("seg");
            if (state is not null) button.Classes.Add(state);
            row.Children.Add(button);
        }

        return row;
    }

    private static Avalonia.Media.IBrush Token(string name) =>
        new Avalonia.Media.SolidColorBrush(
            (Avalonia.Media.Color)Application.Current!.Resources[name + "Color"]!);

    /// <summary>Two made-up port rows, so the cards and the counts have something to show.</summary>
    private static void FillSamplePorts(MainWindowViewModel vm)
    {
        vm.State.NodeCall = "W1ABC-7";
        vm.State.NodeAlias = "GREEN HILL";
        vm.State.Locator = "FN42AA";
        vm.State.Ports.Add(new PortRow(1, "VHF", "Serial KISS", "AX.25", "UP", "1200 baud",
            0, 1245, 3891, 12, 0, 0, ["G7ABC"])
        {
            LastFrameLine = "last frame 4 s ago",
            Spark = " ▁▂▅▂▁▁▃▆▇▂▁",
        });
        vm.State.Ports.Add(new PortRow(2, "HF", "Dire Wolf", "AX.25", "DOWN", "audio device not found",
            0, 194, 820, 3, 0, 0, []));
    }

    private static void ApplyTheme(string name) =>
        AppTheme.Apply(Application.Current, ThemePresets.All.First(theme => theme.Name == name).Palette);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// The Network table with a row selected, in three presets: the selection
    /// shade, the main text on it and the bar at the row's leading edge.
    /// </summary>
    [Fact]
    public Task CaptureNetworkRowSelected() => RunUi(() =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        MainWindowViewModel.ConfigPathOverride =
            Path.Combine(Path.GetTempPath(), "qspacket-capture-selected-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        FillSamplePorts(vm);
        vm.State.NodeTable.SetSource([
            new NodeRow("W1ABC-7", "GREEN HILL", 1, 3),
            new NodeRow("K2DEF-9", "RIVER", 2, 2),
            new NodeRow("N3GHI", "HILLTOP", 3, 1),
            new NodeRow("W4JKL-1", "NORTH FIELD", 4, 0),
        ]);

        vm.ShowNetworkCommand.Execute(null);
        vm.State.ShowTable(0);
        Settle(window);

        vm.State.NodeTable.Selected = vm.State.NodeTable.Rows[1];
        Settle(window);

        foreach (string preset in new[] { "Default", "Night", "Paper" })
        {
            ApplyTheme(preset);
            Settle(window);
            Shot(window, folder, "network-selected-" + preset.ToLowerInvariant());
        }

        ApplyTheme("Default");

        window.Close();
        vm.DisposeAsync().AsTask().Wait();
        MainWindowViewModel.ConfigPathOverride = null;

        return Task.CompletedTask;
    });

    /// <summary>
    /// The Network table with the keyboard in it and no row chosen: the grid's
    /// edge carries the focus ring and no row looks selected.
    /// </summary>
    [Fact]
    public Task CaptureNetworkTableFocus() => RunUi(() =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        MainWindowViewModel.ConfigPathOverride =
            Path.Combine(Path.GetTempPath(), "qspacket-capture-focus-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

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
            new NodeRow("W1ABC-7", "GREEN HILL", 1, 3),
            new NodeRow("K2DEF-9", "RIVER", 2, 2),
            new NodeRow("N3GHI", "HILLTOP", 3, 1),
        ]);

        vm.ShowNetworkCommand.Execute(null);
        vm.State.ShowTable(0);
        Settle(window);

        TextBox box = window.GetVisualDescendants().OfType<TextBox>()
            .First(candidate => candidate.IsEffectivelyVisible && candidate.Name == "TableSearchBox");
        box.Focus(Avalonia.Input.NavigationMethod.Tab);
        Settle(window);

        for (int step = 0; step < 10; step++)
        {
            window.KeyPress(
                Avalonia.Input.Key.Tab,
                Avalonia.Input.RawInputModifiers.None,
                Avalonia.Input.PhysicalKey.Tab,
                null);
            Settle(window);

            if (window.FocusManager?.GetFocusedElement() is DataGrid) break;
        }

        ApplyTheme("Default");
        Settle(window);

        Assert.Null(vm.State.NodeTable.Selected);
        Shot(window, folder, "network-focus");

        window.Close();
        vm.DisposeAsync().AsTask().Wait();
        MainWindowViewModel.ConfigPathOverride = null;

        return Task.CompletedTask;
    });

    /// <summary>
    /// The selected frame's detail: a column beside the traffic table at the
    /// design width, and under the table on a narrow window.
    /// </summary>
    [Fact]
    public Task CaptureTrafficDetail() => RunUi(() =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        MainWindowViewModel.ConfigPathOverride =
            Path.Combine(Path.GetTempPath(), "qspacket-capture-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        vm.ShowNetworkCommand.Execute(null);
        vm.State.SelectTableCommand.Execute("6");

        foreach (string text in new[] { "hello from the node", "second frame", "third frame" })
        {
            var frame = Packet.Ax25.Ax25Frame.Ui(
                Packet.Core.Callsign.Parse("W1ABC-7"),
                Packet.Core.Callsign.Parse("APRS"),
                System.Text.Encoding.ASCII.GetBytes(text),
                Packet.Ax25.Ax25Pid.NoLayer3,
                isCommand: true,
                pollFinal: false,
                digipeaters: []);

            vm.Monitor.Record(1, transmitted: false, frame.ToBytes());
        }

        vm.Monitor.SelectedLine = vm.Monitor.Lines[1];
        Settle(window);
        Shot(window, folder, "traffic-detail");

        // A narrow window: the detail goes under the table.
        window.MinWidth = 640;
        window.Width = 880;
        Settle(window);
        Shot(window, folder, "traffic-detail-narrow");

        window.Close();
        vm.DisposeAsync().AsTask().Wait();
        MainWindowViewModel.ConfigPathOverride = null;

        return Task.CompletedTask;
    });

    /// <summary>
    /// Notices after the move into the status bar: the item with its unread
    /// count, the list it opens with a mail notice and a suggestion, and the
    /// grouped configuration-warning row in Attention.
    /// </summary>
    [Fact]
    public Task CaptureNoticesInTheStatusBar() => RunUi(() =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        MainWindowViewModel.ConfigPathOverride =
            Path.Combine(Path.GetTempPath(), "qspacket-capture-notices-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);
        FillSamplePorts(vm);
        vm.ShowDashboardCommand.Execute(null);

        // One notice that just happened, and one suggestion carrying the
        // Propose change button. The first reading is a baseline, as in a run.
        DateTimeOffset now = DateTimeOffset.Now;

        vm.Notices.Sample(NoticeSample.Empty, now);
        vm.Notices.Sample(new NoticeSample(1, "W1ABC-7", [], [], []), now.AddSeconds(1));
        vm.Notices.SampleAssistant(
            [new AssistantPortFact(1, "VHF", true, "", "", TxDelay: 0)],
            new AssistantNodeFact(TimeSpan.Zero, 1),
            now.AddSeconds(2));

        vm.RefreshDashboard();
        Shot(window, folder, "status-bar-notices");

        vm.Notices.ToggleListCommand.Execute(null);
        Shot(window, folder, "notices-list");

        // The exposure notes Attention does not carry one by one: one row.
        vm.Notices.CloseListCommand.Execute(null);
        vm.IsFirstRun = false;
        vm.Config.NodeCall = "W1ABC-7";
        vm.Config.Ports.Add(new PortConfig { PortNum = 1, Id = "VHF" });
        vm.Config.TelnetEnabled = true;
        vm.Config.TelnetBind = "0.0.0.0";
        vm.Config.TelnetPort = 8010;
        vm.RefreshNotes();
        vm.RefreshDashboard();
        Shot(window, folder, "dashboard-warning-review");

        window.Close();
        vm.DisposeAsync().AsTask().Wait();
        MainWindowViewModel.ConfigPathOverride = null;

        return Task.CompletedTask;
    });

    /// <summary>
    /// Long words at 150%: a long call sign, alias, port name, failure sentence
    /// and service failure. Nothing that carries meaning may be cut off, so the
    /// blocks that hold the words are checked for the room their text needs
    /// before each picture is taken.
    /// </summary>
    [Fact]
    public Task CaptureLongTextAt150() => RunUi(() =>
    {
        string folder = CaptureFolder();
        Directory.CreateDirectory(folder);

        MainWindowViewModel.ConfigPathOverride =
            Path.Combine(Path.GetTempPath(), "qspacket-capture-long-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);
        FillLongTextPorts(vm);

        // A service that failed with a long sentence. It joins Attention as the
        // same fact, so both places are checked in one picture.
        vm.Config.ArdopEnabled = true;
        vm.Config.ArdopCallsign = "W1ABC-7";
        vm.RmsStatus = "running";
        vm.HfState = "Failed: ARDOPCALL is empty, so the ARDOP modem program was never started";
        vm.RefreshServices(force: true);

        vm.ShowDashboardCommand.Execute(null);
        vm.RefreshDashboard();

        while (vm.UiScale < 1.5) vm.ZoomInCommand.Execute(null);

        // Tall enough that the card, Attention, the port cards and the
        // Services line are all in the one picture.
        window.Width = vm.MinWindowWidth;
        window.Height = 1560;
        Settle(window);

        AssertWholeText(window, "G4VERYLONG-15");
        AssertWholeText(window, "THE LONG ASH VALLEY RELAY STATION");
        AssertWholeText(window, "VHF-PACKET-NORTH-REPEATER");
        AssertWholeText(
            window,
            "Port is down: HF-ARDOP-GATEWAY-NORTH (COM254 could not be opened: the device is in use by another program)");
        AssertWholeText(
            window,
            "Failed: ARDOPCALL is empty, so the ARDOP modem program was never started");

        Shot(window, folder, "dashboard-longtext-150pct");

        // Eight ports: the compact rows, with a long name and a long reason.
        for (int n = 4; n <= 9; n++)
        {
            vm.State.Ports.Add(new PortRow(
                n, $"PORT-{n}-VERY-LONG-NAME", "Dire Wolf", "AX.25", "DOWN",
                "audio device not found, so Dire Wolf cannot open the soundcard",
                0, 0, 0, 0, 0, 0, []));
        }

        vm.RefreshDashboard();

        // Taller again: the compact rows come after three cards at this width.
        window.Height = 1800;
        Settle(window);

        AssertWholeText(window, "PORT-9-VERY-LONG-NAME");
        AssertWholeText(window, "audio device not found, so Dire Wolf cannot open the soundcard");

        Shot(window, folder, "dashboard-longtext-rows-150pct");

        window.Close();
        vm.DisposeAsync().AsTask().Wait();
        MainWindowViewModel.ConfigPathOverride = null;

        return Task.CompletedTask;
    });

    /// <summary>The long words: a call sign, an alias and three port names.</summary>
    private static void FillLongTextPorts(MainWindowViewModel vm)
    {
        vm.State.NodeCall = "G4VERYLONG-15";
        vm.State.NodeAlias = "THE LONG ASH VALLEY RELAY STATION";
        vm.State.Locator = "IO92AB";

        vm.State.Ports.Add(new PortRow(
            1, "VHF-PACKET-NORTH-REPEATER", "Dire Wolf", "AX.25", "UP",
            "1200 baud, 8 data bits, 1 stop bit, no parity", 0, 1245, 3891, 12, 0, 0, ["G7LONGSTATION"])
        {
            LastFrameLine = "last frame 4 s ago",
            Spark = " ▁▂▅▂▁▁▃▆▇▂▁",
        });

        vm.State.Ports.Add(new PortRow(
            2, "HF-ARDOP-GATEWAY-SOUTH", "Dire Wolf", "AX.25", "UP",
            "ARDOP 500 Hz, the modem is running and the audio level is low", 0, 194, 820, 3, 0, 0, []));

        vm.State.Ports.Add(new PortRow(
            3, "HF-ARDOP-GATEWAY-NORTH", "Serial KISS", "AX.25", "DOWN",
            "COM254 could not be opened: the device is in use by another program", 0, 0, 0, 0, 0, 0, []));
    }

    /// <summary>
    /// Checks that a block with this text has room for all of it: one line for a
    /// block that does not wrap, and the height its wrapped text needs for one
    /// that does.
    /// </summary>
    private static void AssertWholeText(Window window, string text)
    {
        var block = window.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(candidate => candidate.Text == text && candidate.IsEffectivelyVisible);

        Assert.True(block is not null, $"no visible text block holds \"{text}\"");

        var measure = new Avalonia.Media.FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            Avalonia.Media.FlowDirection.LeftToRight,
            new Avalonia.Media.Typeface(block!.FontFamily.Name, block.FontStyle, block.FontWeight),
            block.FontSize,
            Avalonia.Media.Brushes.Black);

        if (block.TextWrapping == Avalonia.Media.TextWrapping.NoWrap)
        {
            Assert.True(
                measure.Width <= block.Bounds.Width + 1,
                $"\"{text}\" needs {measure.Width:0.#} wide but has {block.Bounds.Width:0.#}");
            return;
        }

        measure.MaxTextWidth = Math.Max(1, block.Bounds.Width);

        Assert.True(
            block.Bounds.Height + 1.5 >= measure.Height,
            $"\"{text}\" needs {measure.Height:0.#} tall but has {block.Bounds.Height:0.#}");
    }

    /// <summary>
    /// Saves one picture and refuses to accept a blank one.
    /// <para>
    /// A headless render that fails halfway still returns a frame, so the test
    /// used to pass while writing an empty image. Counting the colours in the
    /// frame catches that: a blank or half-painted window has almost none.
    /// </para>
    /// </summary>
    private static void Shot(Window window, string folder, string name)
    {
        Settle(window);

        using var frame = window.CaptureRenderedFrame();

        Assert.True(frame is not null, $"the window did not render at all for {name}");

        frame!.Save(Path.Combine(folder, name + ".png"));

        AssertHasContent(frame, name);
    }

    private static void AssertHasContent(Avalonia.Media.Imaging.WriteableBitmap frame, string name)
    {
        using var locked = frame.Lock();

        int stride = locked.RowBytes;
        var pixels = new byte[stride * locked.Size.Height];
        System.Runtime.InteropServices.Marshal.Copy(locked.Address, pixels, 0, pixels.Length);

        var colours = new HashSet<int>();

        for (int y = 0; y < locked.Size.Height; y++)
        for (int x = 0; x < locked.Size.Width * 4; x += 4)
            colours.Add(BitConverter.ToInt32(pixels, y * stride + x));

        Assert.True(
            colours.Count >= MinimumColours,
            $"{name} rendered {colours.Count} colour(s): the picture is blank.");
    }

    /// <summary>The repository's capture folder, found from the test binary upwards.</summary>
    private static string CaptureFolder()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);

        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "QSPacket.sln")))
            folder = folder.Parent;

        return Path.Combine(folder?.FullName ?? AppContext.BaseDirectory, "docs", "ui-redesign", "captures");
    }

    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(RealDataAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}
