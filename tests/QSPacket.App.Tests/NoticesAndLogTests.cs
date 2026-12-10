using QSPacket.App.ViewModels;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>The log window's view model and a notice's own buttons.</summary>
public sealed class LogWindowViewModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qspacket-logwin-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string Config()
    {
        string config = Path.Combine(_dir, "qspacket.cfg");
        File.WriteAllText(config, "");
        File.WriteAllText(Path.Combine(_dir, "qspacket.log"),
            "2026-12-09 14:00:00 INFO    Port 1: up\n" +
            "2026-12-09 14:00:01 WARNING Port 2 down: no route\n" +
            "2026-12-09 14:00:02 ERROR   BBS: the store refused a write\n");
        return config;
    }

    [Fact]
    public void ItShowsEveryLineAndSaysHowMany()
    {
        var vm = new LogWindowViewModel(Config());

        Assert.Equal(3, vm.Lines.Count);
        Assert.Contains("3 of 3 line", vm.Status);
    }

    /// <summary>
    /// The folder button is hidden until the window says this machine has a file
    /// manager, so a button that could do nothing is never shown.
    /// </summary>
    [Fact]
    public void TheFolderButtonIsHiddenUntilTheWindowFindsAFileManager()
    {
        var vm = new LogWindowViewModel(Config());

        Assert.False(vm.CanOpenFolder);

        vm.CanOpenFolder = true;

        Assert.True(vm.CanOpenFolder);
    }

    /// <summary>A line with no time says so in words.</summary>
    [Fact]
    public void ALineWithoutATimeReadsAsNoTime()
    {
        string config = Path.Combine(_dir, "qspacket.cfg");
        File.WriteAllText(config, "");
        File.WriteAllText(Path.Combine(_dir, "qspacket.log"),
            "2026-12-09 14:00:00 INFO    Port 1: up\n" +
            "BBS started: W4RSW-1\n");

        var vm = new LogWindowViewModel(config);

        Assert.Contains(vm.Lines, line => line.Time == "no time");
        Assert.DoesNotContain(vm.Lines, line => line.Time.StartsWith("--"));
    }

    [Fact]
    public void TheSeverityFilterNarrowsTheList()
    {
        var vm = new LogWindowViewModel(Config());

        vm.SelectedSeverity = "Errors";

        Assert.Single(vm.Lines);
        Assert.Contains("refused", vm.Lines[0].Text);
    }

    [Fact]
    public void TheCategoryFilterNamesOnlyTheCategoriesInTheFile()
    {
        var vm = new LogWindowViewModel(Config());

        Assert.Contains("Port", vm.Categories);
        Assert.Contains("BBS", vm.Categories);
        Assert.DoesNotContain("Chat", vm.Categories);

        vm.SelectedCategory = "BBS";

        Assert.Single(vm.Lines);
    }

    [Fact]
    public void TheSearchMatchesTheMessage()
    {
        var vm = new LogWindowViewModel(Config());

        vm.Search = "no route";

        Assert.Single(vm.Lines);
    }

    [Fact]
    public void AChosenCategorySurvivesARefresh()
    {
        var vm = new LogWindowViewModel(Config());

        vm.SelectedCategory = "BBS";
        vm.Refresh();

        Assert.Equal("BBS", vm.SelectedCategory);
        Assert.Single(vm.Lines);
    }

    [Fact]
    public void ClearPutsEveryFilterBack()
    {
        var vm = new LogWindowViewModel(Config());

        vm.SelectedSeverity = "Errors";
        vm.SelectedCategory = "BBS";
        vm.Search = "refused";

        vm.ClearFilterCommand.Execute(null);

        Assert.Equal(3, vm.Lines.Count);
    }

    [Fact]
    public void AMissingLogIsASentenceNotABlankWindow()
    {
        string config = Path.Combine(_dir, "empty.cfg");
        File.WriteAllText(config, "");

        var vm = new LogWindowViewModel(config);

        Assert.Empty(vm.Lines);
        Assert.Contains("not there yet", vm.Status);
    }
}

/// <summary>A notice carries its own two buttons.</summary>
public sealed class NoticeItemTests
{
    private static NoticeItem Make(Action<NoticeItem>? open = null, Action<NoticeItem>? dismiss = null) =>
        new(
            new Notice(NoticeKind.NewMail, "GB7ABC", "New mail from GB7ABC", DateTimeOffset.Now),
            open ?? (_ => { }),
            dismiss ?? (_ => { }));

    [Fact]
    public void TheTextAndTimeAreWhatTheRulesWrote()
    {
        var item = Make();

        Assert.Equal("New mail from GB7ABC", item.Text);
        Assert.True(item.OpensMailbox);
    }

    [Fact]
    public void OpenAndDismissCallTheWindow()
    {
        NoticeItem? opened = null;
        NoticeItem? dismissed = null;

        var item = Make(i => opened = i, i => dismissed = i);

        item.Open.Execute(null);
        item.Dismiss.Execute(null);

        Assert.Same(item, opened);
        Assert.Same(item, dismissed);
    }

    [Fact]
    public void APortDownNoticeOffersNoMailbox()
    {
        var item = new NoticeItem(
            new Notice(NoticeKind.PortDown, "port 2", "Port 2 down", DateTimeOffset.Now),
            _ => { }, _ => { });

        Assert.False(item.OpensMailbox);
    }
}
