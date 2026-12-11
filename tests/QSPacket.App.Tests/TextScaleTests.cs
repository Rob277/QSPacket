using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The text-size setting must change the window floor with the drawing, or the
/// bottom and right edges are clipped at a larger size.
/// </summary>
public class TextScaleTests
{
    private static MainWindowViewModel New() => new()
    {
        ConfigPath = Path.Combine(
            Path.GetTempPath(), "qspacket-scale-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
    };

    [Fact]
    public async Task The_window_floor_is_the_design_size_and_follows_the_text_size()
    {
        await using var main = New();

        // The floor is the design size: 960 never fitted the three columns.
        // The design size lives in ShellLimits, not in the XAML.
        Assert.Equal(1.0, main.UiScale);
        Assert.Equal(QSPacket.Core.Shell.ShellLimits.BaseWindowWidth, main.BaseWindowWidth);
        Assert.Equal(QSPacket.Core.Shell.ShellLimits.BaseWindowHeight, main.BaseWindowHeight);
        Assert.Equal(1200, main.MinWindowWidth);
        Assert.Equal(780, main.MinWindowHeight);
        Assert.Equal(1200, main.StartWindowWidth);
        Assert.Equal(780, main.StartWindowHeight);

        main.ZoomInCommand.Execute(null);

        Assert.True(main.UiScale > 1.0, "one step up must change the scale");
        Assert.Equal(1200 * main.UiScale, main.MinWindowWidth);
        Assert.Equal(780 * main.UiScale, main.MinWindowHeight);
        Assert.Equal(1200 * main.UiScale, main.StartWindowWidth);
        Assert.Equal(780 * main.UiScale, main.StartWindowHeight);

        main.ZoomResetCommand.Execute(null);

        Assert.Equal(1200, main.MinWindowWidth);
        Assert.Equal(780, main.MinWindowHeight);
        Assert.Equal(1200, main.StartWindowWidth);
        Assert.Equal(780, main.StartWindowHeight);
    }
}
