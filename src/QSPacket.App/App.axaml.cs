using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using QSPacket.App.Services;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Settings;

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
            string configPath = MainWindowViewModel.ResolveConfigPath();

            // The settings that used to live in three files are moved into one
            // on the first start of this version, before anything reads them.
            AppSettings.MigrateLegacy(configPath);

            // The sysop's palette, if one was saved. Applied before the window
            // exists, so it opens already in the right colours.
            AppTheme.Apply(this, AppTheme.Load(AppTheme.PathFor(configPath)));

            var viewModel = new MainWindowViewModel();
            var window = new MainWindow { DataContext = viewModel };

            // From here on the node's own threads can reach the window, so their
            // updates are posted to it rather than run where they stand.
            UiDispatch.WindowExists = true;

            viewModel.WindowRequested += (_, which) => window.ShowRequestedWindow(which);

            desktop.MainWindow = window;

            // Start after the window exists, so anything the node reports during
            // startup appears in a console the user can already see.
            desktop.Startup += async (_, _) => await viewModel.StartAsync();

            // Stopping has to be awaited. An async handler on this event runs
            // as async void: the process can exit while Dire Wolf, the BBS
            // store, ARDOP and the CMS relay are still closing, and their
            // files and sockets are left half-written.
            //
            // So the first request is cancelled, the node is stopped, and the
            // lifetime is asked again with nothing left to do.
            bool stopping = false;

            desktop.ShutdownRequested += (_, e) =>
            {
                if (stopping) return;

                e.Cancel = true;
                _ = StopThenExitAsync();
            };

            async Task StopThenExitAsync()
            {
                stopping = true;

                try
                {
                    await viewModel.DisposeAsync();
                }
                catch (Exception ex)
                {
                    // A failed stop must still end the process: the log says
                    // what went wrong, and a window that will not close helps
                    // nobody.
                    WriteCrashLog(ex);
                }

                desktop.Shutdown();
            }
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
