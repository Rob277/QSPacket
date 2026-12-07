using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

public partial class MainWindow : Window
{
    private SetupWizardWindow? _wizard;
    private SetupMenuWindow? _setup;
    private AboutWindow? _about;

    public MainWindow()
    {
        InitializeComponent();
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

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

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                _ = vm.SendCommandCoreAsync();
                break;

            case Key.Up:
                e.Handled = true;
                vm.RecallHistory(-1);
                break;

            case Key.Down:
                e.Handled = true;
                vm.RecallHistory(1);
                break;

            case Key.Tab:
                e.Handled = true;
                vm.CompleteCommand();
                break;
        }
    }

    // -------------------------------------------------------------- windows

    /// <summary>Opens the window the view model asked for.</summary>
    public void ShowRequestedWindow(string which)
    {
        var vm = ViewModel;
        if (vm is null) return;

        switch (which)
        {
            case "wizard":
                ShowWizard(vm);
                break;
            case "setup":
                ShowSetup(vm);
                break;
            case "about":
                ShowAbout();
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

    private void ShowSetup(MainWindowViewModel vm)
    {
        if (_setup is { IsVisible: true })
        {
            _setup.Activate();
            return;
        }

        try
        {
            _setup = new SetupMenuWindow { DataContext = new SetupMenuViewModel(vm) };
            _setup.Closed += (_, _) => _setup = null;
            _setup.Show(this);
        }
        catch (Exception ex)
        {
            _setup = null;
            vm.AppendLine(ConsoleLineKind.Error, $"Could not open setup: {ex.Message}");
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

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Keeps the console scrolled to the newest line. Scrolling is deferred to
    /// the UI thread's next pass, because the item has to be laid out before
    /// there is anything to scroll to.
    /// </summary>
    public void ScrollConsoleToEnd()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var output = this.FindControl<TextBox>("ConsoleOutput");
            if (output is not null) output.CaretIndex = output.Text?.Length ?? 0;
        }, DispatcherPriority.Background);
    }
}
