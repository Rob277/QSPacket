using System;
using System.Linq;
using System.Reflection;
using Avalonia;

namespace QSPacket.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // The version has to be readable with no display: CI asks for it right
        // after a publish, and a bug report wants it before anything is opened.
        if (args.Any(a => string.Equals(a, "--version", StringComparison.OrdinalIgnoreCase)))
        {
            string? version = typeof(Program).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion
                ?? typeof(Program).Assembly.GetName().Version?.ToString(3)
                ?? "unknown";

            Console.WriteLine(version);
            return;
        }

        // --config <path> runs this copy against another configuration, so a
        // second node can be started on the same computer without touching the
        // first one's files. Everything else the node writes sits beside it.
        for (int i = 0; i < args.Length; i++)
        {
            string argument = args[i];

            if (argument.Equals("--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                ViewModels.MainWindowViewModel.ConfigPathOverride = args[++i];
                continue;
            }

            const string prefix = "--config=";

            if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                ViewModels.MainWindowViewModel.ConfigPathOverride = argument[prefix.Length..];
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
