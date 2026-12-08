using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using QSPacket.App.Services;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;

namespace QSPacket.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // A window that fails to open must say why. Without this, an exception
        // in a window's constructor is swallowed and the menu item simply
        // appears to do nothing.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog(e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLog(e.Exception);
            e.SetObserved();
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The sysop's palette, if one was saved. Applied before the window
            // exists, so it opens already in the right colours.
            AppTheme.Apply(
                this,
                AppTheme.Load(AppTheme.PathFor(MainWindowViewModel.DefaultConfigPath())));

            var viewModel = new MainWindowViewModel();
            var window = new MainWindow { DataContext = viewModel };

            viewModel.WindowRequested += (_, which) => window.ShowRequestedWindow(which);

            desktop.MainWindow = window;

            // Start after the window exists, so anything the node reports during
            // startup appears in a console the user can already see.
            desktop.Startup += async (_, _) => await viewModel.StartAsync();
            desktop.ShutdownRequested += async (_, _) => await viewModel.DisposeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Records a crash next to the configuration, so a sysop can send it on.
    /// </summary>
    private static void WriteCrashLog(Exception? exception)
    {
        if (exception is null) return;

        try
        {
            string dir = Path.GetDirectoryName(MainWindowViewModel.DefaultConfigPath()) ?? ".";
            Directory.CreateDirectory(dir);

            File.AppendAllText(
                Path.Combine(dir, "qspacket-errors.log"),
                $"[{DateTimeOffset.Now:u}] {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Logging a crash must never itself crash the process.
        }
    }
}
