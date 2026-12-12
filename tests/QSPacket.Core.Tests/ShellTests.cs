using QSPacket.Core.Shell;
using Xunit;

namespace QSPacket.Core.Tests;

public sealed class ShellStateTests
{
    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".json");

    [Fact]
    public void ASavedLayoutComesBack()
    {
        string path = TempPath();

        try
        {
            ShellStore.Save(path, new ShellState
            {
                LeftCollapsed = true,
                RightWidth = 420,
                TextScalePercent = 120,
            });

            ShellState state = ShellStore.Load(path);

            Assert.True(state.LeftCollapsed);
            Assert.False(state.RightCollapsed);
            Assert.Equal(420, state.RightWidth);
            Assert.Equal(120, state.TextScalePercent);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AMissingFileMeansTheShippedLayout()
    {
        ShellState state = ShellStore.Load(TempPath());

        Assert.False(state.LeftCollapsed);
        Assert.Equal(ShellLimits.DefaultLeftWidth, state.LeftWidth);
        Assert.Equal(100, state.TextScalePercent);
    }

    /// <summary>A half-written file must not stop the window opening.</summary>
    [Fact]
    public void ABrokenFileMeansTheShippedLayout()
    {
        string path = TempPath();

        try
        {
            File.WriteAllText(path, "{ \"LeftWidth\": 12, ");

            ShellState state = ShellStore.Load(path);

            Assert.Equal(ShellLimits.DefaultLeftWidth, state.LeftWidth);
            Assert.Equal(100, state.TextScalePercent);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A hand-edited file must not be able to hide the console.</summary>
    [Fact]
    public void ASavedWidthIsBroughtInsideTheLimits()
    {
        string path = TempPath();

        try
        {
            File.WriteAllText(path, "{ \"shell\": { \"LeftWidth\": 4000, \"RightWidth\": 1 } }");

            ShellState state = ShellStore.Load(path);

            Assert.Equal(ShellLimits.MaxLeftWidth, state.LeftWidth);
            Assert.Equal(ShellLimits.MinRightWidth, state.RightWidth);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AWidthThatIsNotANumberFallsBackToTheMinimum()
    {
        Assert.Equal(ShellLimits.MinLeftWidth, ShellLimits.ClampLeftWidth(double.NaN));
        Assert.Equal(ShellLimits.MinRightWidth, ShellLimits.ClampRightWidth(double.PositiveInfinity));
    }

    [Fact]
    public void ScaleStepsSnapAndClamp()
    {
        Assert.Equal(100, ShellLimits.ClampScale(0));
        Assert.Equal(110, ShellLimits.ClampScale(107));
        Assert.Equal(80, ShellLimits.ClampScale(20));
        Assert.Equal(160, ShellLimits.ClampScale(400));
    }

    [Fact]
    public void NormaliseBringsEveryValueInside()
    {
        ShellState state = ShellLimits.Normalise(new ShellState
        {
            LeftWidth = 10,
            RightWidth = 900,
            TextScalePercent = 133,
        });

        Assert.Equal(ShellLimits.MinLeftWidth, state.LeftWidth);
        Assert.Equal(ShellLimits.MaxRightWidth, state.RightWidth);
        Assert.Equal(130, state.TextScalePercent);
    }
}

public sealed class CommandPaletteTests
{
    [Fact]
    public void AnEmptySearchShowsTheCatalogueInOrder()
    {
        IReadOnlyList<PaletteItem> items = CommandPalette.Filter("   ");

        Assert.Equal(CommandPalette.Catalogue.Count, items.Count);
        Assert.Equal("Console", items[0].Title);
    }

    /// <summary>Typing a command name must not bury it under a sentence about it.</summary>
    [Fact]
    public void AnExactCommandNameComesFirst()
    {
        IReadOnlyList<PaletteItem> items = CommandPalette.Filter("ports");

        Assert.Equal("PORTS", items[0].Title);
        Assert.Equal(PaletteKind.Command, items[0].Kind);
    }

    [Fact]
    public void AScreenIsFoundByItsName()
    {
        IReadOnlyList<PaletteItem> items = CommandPalette.Filter("dashboard");

        Assert.Equal("Dashboard", items[0].Title);
        Assert.Equal("table:7", items[0].Key);
    }

    [Fact]
    public void ACommandThatNeedsAnAnswerIsNeverRunnable()
    {
        IReadOnlyList<PaletteItem> items = CommandPalette.Filter("connect");

        Assert.Equal(PaletteKind.Answer, items[0].Kind);
        Assert.EndsWith(" ", items[0].Key);
        Assert.Equal("C ", items[0].Key);
    }

    [Fact]
    public void NoMatchIsAnEmptyList()
    {
        Assert.Empty(CommandPalette.Filter("zzzzz"));
    }

    [Fact]
    public void TheDetailIsSearchedLast()
    {
        IReadOnlyList<PaletteItem> items = CommandPalette.Filter("NET/ROM");

        Assert.NotEmpty(items);
        Assert.Contains(items, i => i.Title == "Routes table");
    }

    /// <summary>The window switches on these keys; a typo here would do nothing.</summary>
    [Fact]
    public void EveryScreenKeyIsOneTheWindowKnows()
    {
        string[] known = ["console", "network", "setup", "wizard", "applications", "mailbox", "users",
            "log", "forwarding", "topology", "map", "statistics", "webpage", "about",
            "setup:station", "setup:start", "setup:ports", "setup:beacons", "setup:network",
            "setup:callsigns", "setup:models", "setup:theme",
            "table:0", "table:1", "table:2", "table:3", "table:4", "table:5", "table:6", "table:7"];

        foreach (PaletteItem screen in CommandPalette.Catalogue.Where(i => i.Kind == PaletteKind.Screen))
            Assert.Contains(screen.Key, known);
    }

    /// <summary>The command list is the node's own help list.</summary>
    [Fact]
    public void EveryCommandIsOneTheNodeAnswers()
    {
        string[] known = ["I", "N", "R", "P", "MH", "L", "U", "S", "B", "CHAT", "CMSTEST",
            "PASSWORD", "CONFIRM", "FWDLIST", "C ", "LOOKUP ", "LICCHECK ", "FWD ", "HFCALL ", "ASK ", "MH "];

        foreach (PaletteItem command in CommandPalette.Catalogue.Where(i => i.Kind != PaletteKind.Screen))
            Assert.Contains(command.Key, known);
    }

    /// <summary>
    /// A sysop who knows the BBS command looks it up by that name. WP is not a
    /// node command, so the entry is the user list the window shows, and the
    /// word is in the detail so the search still finds it.
    /// </summary>
    [Fact]
    public void TheWhitePagesAreFoundByTheBbsCommandName()
    {
        IReadOnlyList<PaletteItem> items = CommandPalette.Filter("WP");

        Assert.Contains(items, i => i.Title == "White pages");
    }

    [Fact]
    public void NoEntryAppearsTwice()
    {
        var titles = CommandPalette.Catalogue.Select(i => i.Title).ToList();

        Assert.Equal(titles.Count, titles.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
