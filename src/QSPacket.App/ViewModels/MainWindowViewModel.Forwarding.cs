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
    /// The controls the forwarding window may use. Each one changes what the
    /// next cycle will do and sends nothing, so a sysop can clear a stuck peer
    /// without putting a frame on the air by accident.
    /// </summary>
    public IForwardingControls ForwardingControls() => new LiveForwardingControls(this);

    /// <summary>
    /// Whether forwarding has this peer held, asked by the mailbox so expiry
    /// leaves that peer's mail alone. False when the node is not running, which
    /// the mailbox reads together with the other sparing rules.
    /// </summary>
    public bool IsForwardPeerHeld(string callsign) =>
        _host?.ForwardState?.For(callsign).Held ?? false;

    /// <summary>
    /// Whether forwarding still owes this message to a peer, asked of the node's
    /// own send queue so the mailbox's expiry plan counts what will really be
    /// sent. With no running node the old answer stands: not marked forwarded
    /// means still owed, which keeps mail rather than deleting it.
    /// </summary>
    public bool IsMessageStillOwed(BbsMessage message) =>
        _host?.Mailbox?.Forwarding?.IsOwedToAnyPeer(message) ?? !message.Forwarded;

    private ForwardPeerConfig? PeerFor(string callsign) =>
        Config.ForwardPeers.FirstOrDefault(p =>
            string.Equals(p.Callsign, callsign, StringComparison.OrdinalIgnoreCase));

    /// <summary>The policy a peer is using, with the node interval as its fallback.</summary>
    public ForwardPolicy ForwardPolicyFor(string callsign) =>
        (PeerFor(callsign)?.Policy(Config.ForwardIntervalMinutes)) ?? ForwardPolicies.Default;

    /// <summary>
    /// Saves an edited schedule into the working config and writes the file.
    /// The node learns of it on the next reload, which the caller offers.
    /// </summary>
    public async Task<IReadOnlyList<string>> SaveForwardPolicyAsync(string callsign, ForwardPolicy policy)
    {
        var peer = PeerFor(callsign);
        if (peer is null) return [$"{callsign} is not in the config any more."];

        peer.ForwardIntervalMinutes = policy.IntervalMinutes;
        peer.WindowStartHour = policy.WindowStartHour;
        peer.WindowEndHour = policy.WindowEndHour;
        peer.RetryLimit = policy.RetryLimit;

        await SaveConfigAsync();
        return [];
    }

    /// <summary>
    /// The live controls. Every sentence is in the words the peer block uses, so
    /// the sysop reads the same reason in the list and in the status line.
    /// </summary>
    private sealed class LiveForwardingControls(MainWindowViewModel owner) : IForwardingControls
    {
        public ForwardPolicy PolicyFor(string callsign) => owner.ForwardPolicyFor(callsign);

        public string AskNow(string callsign)
        {
            var store = owner._host?.ForwardState;
            if (store is null) return "The node is not running, so nothing was asked for.";

            var decision = store.AskNow(callsign, owner.ForwardPolicyFor(callsign), DateTimeOffset.Now);
            return decision.Reason;
        }

        public string Retry(string callsign)
        {
            var store = owner._host?.ForwardState;
            if (store is null) return "The node is not running, so nothing was cleared.";

            store.Retry(callsign);
            owner.AppendLine(ConsoleLineKind.Info, $"Forward to {callsign}: the failures and the hold were cleared by the sysop.");
            return $"{callsign} may be tried at the next cycle.";
        }

        public string SetHeld(string callsign, bool held)
        {
            var store = owner._host?.ForwardState;
            if (store is null) return "The node is not running, so nothing was held.";

            store.Hold(callsign, held);
            owner.AppendLine(ConsoleLineKind.Info,
                $"Forward to {callsign}: {(held ? "held" : "released")} by the sysop.");
            return held ? $"{callsign} is held and will not be tried." : $"{callsign} is released.";
        }

        public async Task<IReadOnlyList<string>> SaveScheduleAsync(string callsign, ForwardPolicy policy)
        {
            var problems = await owner.SaveForwardPolicyAsync(callsign, policy);
            if (problems.Count == 0)
            {
                owner.AppendLine(ConsoleLineKind.Info,
                    $"Forward to {callsign}: schedule saved. Reload the configuration to apply it.");
            }

            return problems;
        }
    }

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
                        message.StoredAt,
                        _host?.ForwardState?.PriorityOf(peer.Callsign, message.Number) ?? 0));
                }
            }

            // A session this window holds open to the peer is the one reason it
            // can see for a queue that is ready but not moving.
            bool open = Terminals.Any(t =>
                !t.IsConsole && t.RemoteCall.Length > 0 &&
                string.Equals(t.RemoteCall, peer.Callsign, StringComparison.OrdinalIgnoreCase));

            var state = _host?.ForwardState?.For(peer.Callsign);
            ForwardPolicy policy = peer.Policy(config.ForwardIntervalMinutes);
            bool stuck = state is not null && state.Failures >= policy.RetryLimit;

            // The window is a fact about the peer, so the view can say it
            // without holding a clock of its own.
            bool outside = !ForwardPolicies.IsWindowOpen(
                policy.WindowStartHour, policy.WindowEndHour,
                TimeOnly.FromDateTime(DateTime.Now));

            peers.Add(new ForwardPeerSnapshot(
                peer.Callsign, peer.PortNum, messages, open, stuck,
                state?.Held ?? false, outside));
        }

        IReadOnlyList<QSPacket.Core.Node.RuntimeEvent> events =
            _host?.Events.Snapshot() ?? [];

        TimeSpan? interval = config.ForwardIntervalMinutes > 0
            ? TimeSpan.FromMinutes(config.ForwardIntervalMinutes)
            : null;

        return ForwardingView.Build(peers, ForwardingView.AttemptsFrom(events), events, interval, DateTimeOffset.Now);
    }
}
