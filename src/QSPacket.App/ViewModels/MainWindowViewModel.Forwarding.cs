using System.Text;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Bbs;
using QSPacket.Core.Config;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The forwarding queue, as a window.
/// <para>
/// This is a reading of state the node already keeps: the pending mail in the
/// store, the peers in the config, the session tabs in this window and the
/// forwarding lines in the runtime log. It adds no schedule, sends nothing and
/// changes nothing, so opening it can never put a frame on the air.
/// </para>
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Opens the forwarding window, which refreshes itself.</summary>
    [RelayCommand]
    private void OpenForwarding() => WindowRequested?.Invoke(this, "forwarding");

    /// <summary>
    /// Builds the view's report from the live node. Called once a second while
    /// the window is open; a node that is not running still answers, with an
    /// empty queue rather than a blank box.
    /// </summary>
    public ForwardingReport BuildForwardingReport()
    {
        QspacketConfig config = Config;

        BbsStore? store = Mailbox?.Store;

        var peers = new List<ForwardPeerSnapshot>();

        foreach (ForwardPeerConfig peer in config.ForwardPeers)
        {
            if (string.IsNullOrWhiteSpace(peer.Callsign)) continue;

            var messages = new List<ForwardMessageSnapshot>();

            if (store is not null)
            {
                foreach (BbsMessage message in store.PendingForwardFor(peer.Callsign))
                {
                    messages.Add(new ForwardMessageSnapshot(
                        message.Number,
                        message.From,
                        string.Join(", ", message.To.Concat(message.Cc)),
                        Encoding.UTF8.GetByteCount(message.Body) + Encoding.UTF8.GetByteCount(message.Subject),
                        message.StoredAt));
                }
            }

            // A session this window holds open to the peer is the one reason it
            // can see for a queue that is ready but not moving.
            bool open = Terminals.Any(t =>
                !t.IsConsole && t.RemoteCall.Length > 0 &&
                string.Equals(t.RemoteCall, peer.Callsign, StringComparison.OrdinalIgnoreCase));

            peers.Add(new ForwardPeerSnapshot(peer.Callsign, peer.PortNum, messages, open));
        }

        IReadOnlyList<QSPacket.Core.Node.RuntimeEvent> events =
            _host?.Events.Snapshot() ?? [];

        TimeSpan? interval = config.ForwardIntervalMinutes > 0
            ? TimeSpan.FromMinutes(config.ForwardIntervalMinutes)
            : null;

        return ForwardingView.Build(peers, ForwardingView.AttemptsFrom(events), events, interval, DateTimeOffset.Now);
    }
}
