using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The exit prompt. The window asks only when something is live, and the
/// sentence it shows has to say which kind of work would end.
/// </summary>
public class ShutdownSummaryTests
{
    [Fact]
    public void NothingLive_GivesNoPrompt()
    {
        Assert.Null(MainWindowViewModel.DescribeLiveWork(0, false));
    }

    [Fact]
    public void OneSession_IsReportedInTheSingular()
    {
        Assert.Equal("1 session is still open.", MainWindowViewModel.DescribeLiveWork(1, false));
    }

    [Fact]
    public void SeveralSessions_AreCounted()
    {
        Assert.Equal("3 sessions are still open.", MainWindowViewModel.DescribeLiveWork(3, false));
    }

    [Fact]
    public void ForwardingAlone_IsReported()
    {
        Assert.Equal(
            "A forwarding run is in progress.",
            MainWindowViewModel.DescribeLiveWork(0, true));
    }

    [Fact]
    public void SessionsAndForwarding_AreBothNamed()
    {
        Assert.Equal(
            "2 sessions are still open and a forwarding run is in progress.",
            MainWindowViewModel.DescribeLiveWork(2, true));
    }
}
