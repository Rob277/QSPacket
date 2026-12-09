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

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
