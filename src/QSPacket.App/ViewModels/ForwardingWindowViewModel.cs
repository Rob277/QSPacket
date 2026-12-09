using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using QSPacket.Core.Bbs;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The forwarding window: one block per peer, refreshed from whatever the
/// caller can see.
/// <para>
/// The provider is passed in rather than reached for, so the window can be
/// tested with a fixed report and no node, and so a slow reading can never
/// happen on a background thread the caller does not control.
/// </para>
/// </summary>
public sealed partial class ForwardingWindowViewModel : ObservableObject
{
    private readonly Func<ForwardingReport> _provider;

    public ForwardingWindowViewModel(Func<ForwardingReport> provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        Refresh();
    }

    public ObservableCollection<ForwardingPeer> Peers { get; } = [];

    [ObservableProperty] private string _summaryLine = "";

    [ObservableProperty] private string _summarySecondLine = "";

    [ObservableProperty] private string _status = "";

    [ObservableProperty] private string _updatedAt = "never";

    /// <summary>Reads the state again. Safe to call from a test.</summary>
    public void Refresh()
    {
        ForwardingReport report;

        try
        {
            report = _provider();
        }
        catch (Exception ex)
        {
            // A reading that fails must say so in this window: a blank list
            // would look like a node with nothing to send.
            Status = $"Could not read the forwarding state: {ex.Message}";
            return;
        }

        SummaryLine = report.Summary.Line;
        SummarySecondLine = report.Summary.SecondLine;

        Peers.Clear();
        foreach (ForwardingPeer peer in report.Peers) Peers.Add(peer);

        UpdatedAt = DateTimeOffset.Now.ToString("HH:mm:ss");
        Status = report.Peers.Count == 0
            ? report.Summary.Line
            : $"{report.Peers.Count} {(report.Peers.Count == 1 ? "peer" : "peers")} listed. " +
              "Nothing here sends or changes anything.";
    }
}
