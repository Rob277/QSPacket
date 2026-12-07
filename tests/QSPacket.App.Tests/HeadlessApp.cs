using Avalonia;
using Avalonia.Headless;
using QSPacket.App;
using QSPacket.App.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace QSPacket.App.Tests;

/// <summary>
/// The application the headless UI tests run. It is the real <see cref="App"/>,
/// so the styles, theme and compiled bindings under test are the ones that ship.
/// </summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
