using System.IO;
using System.Text;
using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.NetRom.Transport;
using QSPacket.Core.Bbs;
using QSPacket.Core.Chat;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Rms;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using static QSPacket.Core.Services.LlmCommandService;

namespace QSPacket.Core.Services;

public sealed partial class NodeCommandServer
{
    /// <summary>
    /// True when a station is one of this node's forwarding partners, matched on
    /// the base callsign so a partner that dials from its node call is still
    /// recognised as the board it forwards with.
    /// </summary>
    private bool IsForwardingPartner(string callsign) =>
        _config().ForwardPeers.Any(peer =>
            peer.Callsign.Length > 0 && BbsCalls.SameBoard(peer.Callsign, callsign));

    private static bool DetectInboundForward(string line)
    {
        // FBB SID: starts with '[' followed by alphanumeric (version),
        // then '-' and capability letters, ending with '$'.
        // BPQ also auto-detects ";FW:" lines per the LinBPQ compat spec.
        ReadOnlySpan<char> s = line.TrimStart().AsSpan();
        return s.Length > 2 && (s[0] == '[' && char.IsLetterOrDigit(s.Length > 1 ? s[1] : ' ')
            || s.StartsWith(";FW:", StringComparison.OrdinalIgnoreCase));
    }

    private async Task HandleInboundForwardAsync(StationContext context, Ax25Session session)
    {
        if (BbsForwarding is null) return;
        string peer = context.Callsign;

        // One exchange per arrived session. The connection is reported more than
        // once, under different callsign keys (with a SSID and bare), so a guard
        // on the station context let a second exchange start beside the first
        // and stall on the same link. The session itself is the one key that
        // cannot differ.
        lock (_inboundGate)
        {
            if (!_inboundForwards.Add(session)) return;
        }

        try
        {
            // A call is reported connected a moment before the link will carry
            // data, and the answerer speaks first: its SID sent into that gap
            // was dropped, and the caller then waited for an answer that had
            // already gone. Wait for the session to settle, then answer.
            for (int waited = 0; waited < 5_000; waited += 100)
            {
                if (session.CurrentState.Equals("Connected", StringComparison.OrdinalIgnoreCase)) break;
                await Task.Delay(100).ConfigureAwait(false);
            }

            await Task.Delay(250).ConfigureAwait(false);

            // The peer dialled this node, so this side is the answerer and sends
            // its SID first. A caller on this side waits for a SID that nobody
            // sends, which is exactly how both ends stalled.
            var exchange = new BbsForwardingExchange(
                BbsForwarding, peer, context.PortNum, session, _sessions,
                msg => Logged?.Invoke(this, new ServerLogEventArgs
                {
                    Callsign = peer,
                    PortNum = context.PortNum,
                    Message = msg.Trim(),
                }),
                role: Packet.Fbb.FbbRole.Answerer);
            var result = await exchange.StartAsync().ConfigureAwait(false);
            _sessions.Disconnect(context.PortNum, peer, "Forwarding complete");
            context.InboundForwardingStarted = false;
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = peer,
                PortNum = context.PortNum,
                Message = result.Failure is null
                    ? $"Inbound forward: sent {result.Sent}, received {result.Received}"
                    : $"Inbound forward failed: {result.Failure}",
            });
        }
        catch (Exception ex)
        {
            _sessions.Disconnect(context.PortNum, peer, "Forward error");
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = peer,
                PortNum = context.PortNum,
                Message = $"Inbound forward error: {ex.Message}",
            });
            context.InboundForwardingStarted = false;
        }
        finally
        {
            lock (_inboundGate)
            {
                _inboundForwards.Remove(session);
            }
        }
    }

    private void HandleCmsTest(StationContext context)
    {
        if (!context.IsSysop)
        {
            Send(context, "CMSTEST requires sysop privilege. Use PASSWORD first.");
            SendPrompt(context);
            return;
        }

        QspacketConfig config = _config();
        string password = config.CmsPassword.Trim();

        if (password.Length == 0)
        {
            Send(context, "No Winlink password is configured. Set CMSPASSWORD (the account's WebMail password).");
            SendPrompt(context);
            return;
        }

        if (Bbs is null)
        {
            Send(context, "CMSTEST needs the mailbox. Enable the BBS and the Winlink RMS gateway first.");
            SendPrompt(context);
            return;
        }

        string callsign = config.Applications
            .FirstOrDefault(a => a.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase))
            ?.Callsign.Trim().ToUpperInvariant() is { Length: > 0 } rmsCall
                ? rmsCall
                : _runtime.Identity.NodeCall;

        Send(context, $"Testing the CMS login as {callsign} at {config.CmsHost}:{config.CmsPort}; no mail is sent.");
        SendPrompt(context);

        _ = CmsTestAsync(context, callsign, password, config);
    }

    private async Task CmsTestAsync(
        StationContext context, string callsign, string password, QspacketConfig config)
    {
        try
        {
            var options = new CmsOptions(callsign, password, config.CmsHost.Trim(), config.CmsPort);
            var client = new CmsClient(options, Bbs!.Store);
            CmsResult result = await client.ProbeAsync().ConfigureAwait(false);

            string answer = result.Success
                ? $"CMS login accepted for {callsign}. " +
                  (result.Forwarders.Count > 0
                      ? $"Forwarders: {string.Join(' ', result.Forwarders)}. "
                      : "No forwarder list was sent. ") +
                  "No mail was exchanged."
                : $"CMS login was not accepted: {result.Failure ?? "the CMS refused the session"}";

            _sessions.SendRaw(context.PortNum, context.Callsign, $"\r{answer}\r");
        }
        catch (Exception ex)
        {
            _sessions.SendRaw(context.PortNum, context.Callsign,
                $"\rCMS login test failed: {ex.Message}\r");
        }
    }

    private void HandleHfCall(StationContext context, string[] parts)
    {
        if (!context.IsSysop)
        {
            Send(context, "HFCALL requires sysop privilege. Use PASSWORD first.");
            SendPrompt(context);
            return;
        }

        if (Ardop is null)
        {
            Send(context, "ARDOP is not running on this node. Enable Winlink HF in Setup with a modem connected.");
            SendPrompt(context);
            return;
        }

        if (parts.Length < 2)
        {
            Send(context, "Usage: HFCALL <callsign>");
            SendPrompt(context);
            return;
        }

        string peer = parts[1].ToUpperInvariant();

        Send(context, $"Calling {peer} over ARDOP. It may take a minute to establish the link.");
        SendPrompt(context);

        _ = HfCallAsync(context, peer);
    }

    private async Task HfCallAsync(StationContext context, string peer)
    {
        try
        {
            var result = await Ardop!.PollAsync(peer).ConfigureAwait(false);

            _sessions.SendRaw(context.PortNum, context.Callsign, result.Failure is null
                ? $"\rHF exchange with {peer}: {result.Sent} sent, {result.Received} received\r"
                : $"\rHF exchange with {peer} failed: {result.Failure}\r");
        }
        catch (Exception ex)
        {
            _sessions.SendRaw(context.PortNum, context.Callsign,
                $"\rHF call to {peer} failed: {ex.Message}\r");
        }
        finally
        {
            SendPrompt(context);
        }
    }

    private void HandleForwardAdd(StationContext context, string[] parts)
    {
        if (!context.IsSysop) { Send(context, "FWDADD requires sysop privilege. Use PASSWORD first."); SendPrompt(context); return; }
        if (parts.Length < 2) { Send(context, "Usage: FWDADD <callsign> [personal:yes/no]"); SendPrompt(context); return; }
        var config = _config();
        string peer = parts[1].ToUpperInvariant();
        bool personal = parts.Length > 2 && parts[2].Equals("yes", StringComparison.OrdinalIgnoreCase);
        if (config.ForwardPeers.Any(p => string.Equals(p.Callsign, peer, StringComparison.OrdinalIgnoreCase)))
        { Send(context, $"{peer} is already a forwarding peer. Use FWDDROP first to change settings."); SendPrompt(context); return; }
        config.ForwardPeers.Add(new Core.Config.ForwardPeerConfig { Callsign = peer, ForwardPersonalMail = personal });
        Send(context, $"Forwarding peer {peer} added (personal mail: {(personal ? "yes" : "no")}).");
        SendPrompt(context);
        Logged?.Invoke(this, new ServerLogEventArgs { Callsign = context.Callsign, PortNum = context.PortNum, Message = $"added forwarding peer {peer}" });
        _ = PersistConfigAsync($"forwarding peer {peer}");
    }

    private void HandleForwardDrop(StationContext context, string[] parts)
    {
        if (!context.IsSysop) { Send(context, "FWDDROP requires sysop privilege. Use PASSWORD first."); SendPrompt(context); return; }
        if (parts.Length < 2) { Send(context, "Usage: FWDDROP <callsign>"); SendPrompt(context); return; }
        var config = _config();
        string peer = parts[1].ToUpperInvariant();
        int removed = config.ForwardPeers.RemoveAll(p => string.Equals(p.Callsign, peer, StringComparison.OrdinalIgnoreCase));
        Send(context, removed > 0 ? $"{peer} removed from forwarding list." : $"{peer} was not in the forwarding list.");
        SendPrompt(context);

        if (removed > 0) _ = PersistConfigAsync($"removed forwarding peer {peer}");
    }

    private async Task PersistConfigAsync(string what)
    {
        if (SaveConfig is null) return;

        try
        {
            await SaveConfig().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = "node",
                PortNum = 0,
                Message = $"could not save the configuration after {what}: {ex.Message}",
            });
        }
    }

    private void HandleForwardList(StationContext context)
    {
        var peers = _config().ForwardPeers;
        if (peers.Count == 0) { Send(context, "No forwarding peers are configured."); SendPrompt(context); return; }
        Send(context, "Forwarding peers:");
        Send(context, "Callsign       Personal  Port");
        foreach (var p in peers)
            Send(context, $"{p.Callsign,-14} {(p.ForwardPersonalMail ? "yes" : "no"),-9} {p.PortNum}");
        SendPrompt(context);
    }

    private void HandleForwardAll(StationContext context)
    {
        if (!context.IsSysop) { Send(context, "FWDALL requires sysop privilege. Use PASSWORD first."); SendPrompt(context); return; }
        var peers = _config().ForwardPeers;
        if (peers.Count == 0) { Send(context, "No forwarding peers are configured."); SendPrompt(context); return; }
        Send(context, $"Forwarding to {peers.Count} peer(s)...");
        SendPrompt(context);
        foreach (var p in peers)
        {
            if (!string.IsNullOrWhiteSpace(p.Callsign))
                _ = ForwardAndDeliverAsync(context, p.Callsign.ToUpperInvariant(), p.PortNum);
        }
    }

    private void HandleForward(StationContext context, string[] parts)
    {
        if (!context.IsSysop)
        {
            Send(context, "FWD requires sysop privilege. Use PASSWORD first.");
            SendPrompt(context);
            return;
        }

        if (BbsForwarding is null)
        {
            Send(context, "No BBS is configured, so there is nothing to forward.");
            SendPrompt(context);
            return;
        }

        if (parts.Length < 2)
        {
            Send(context, "Usage: FWD <peer-callsign> [<port-number>]");
            SendPrompt(context);
            return;
        }

        string peer = parts[1].ToUpperInvariant();
        int portNum = parts.Length > 2 && int.TryParse(parts[2], out int pn) ? pn : 0;

        if (portNum <= 0)
        {
            // A VARA channel is preferred for a forward when it can take the
            // call: the ACTIVE one first, then any listening channel. It is a
            // point-to-point link, so no NET/ROM route is involved.
            PortConfig? channel = VaraChannels.ChooseForOutbound(
                _config().Ports,
                port => Ports?.VaraStatus(port) ?? VaraChannelStatus.Down,
                out string why);

            if (channel is not null)
            {
                portNum = channel.PortNum;
                Send(context, $"Forwarding to {peer} on {channel.Id} (port {portNum}): {why}.");
                SendPrompt(context);
                _ = ForwardAndDeliverAsync(context, peer, portNum);
                return;
            }
        }

        // Otherwise find the first port that has an active session listener.
        if (portNum <= 0)
        {
            var active = _runtime.Ports
                .Where(p => p.IsActive && p.Quality > 0)
                .OrderBy(p => p.PortNum)
                .FirstOrDefault();

            if (active is null)
            {
                Send(context, "No active port with NET/ROM quality is available for forwarding.");
                SendPrompt(context);
                return;
            }

            portNum = active.PortNum;
        }

        Send(context, $"Forwarding to {peer} on port {portNum}...");
        SendPrompt(context);

        _ = ForwardAndDeliverAsync(context, peer, portNum);
    }

    private async Task ForwardAndDeliverAsync(StationContext context, string peer, int portNum)
    {
        if (BbsForwarding is null) return;

        try
        {
            // Connect to the peer via AX.25.
            var session = await _sessions
                .ConnectAsync(portNum, peer, CancellationToken.None)
                .ConfigureAwait(false);

            var exchange = new BbsForwardingExchange(
                BbsForwarding, peer, portNum, session, _sessions,
                msg =>
                {
                    // The sysop's own console may have gone by the time the
                    // exchange finishes, so a reason for sending nothing is
                    // logged as well as shown.
                    _sessions.SendRaw(context.PortNum, context.Callsign, msg);
                    Logged?.Invoke(this, new ServerLogEventArgs
                    {
                        Callsign = peer,
                        PortNum = portNum,
                        Message = msg.Trim(),
                    });
                });

            var result = await exchange.StartAsync().ConfigureAwait(false);

            // Clean up the outbound session.
            _sessions.Disconnect(portNum, peer, "Forwarding complete");

            string summary = result.Failure is not null
                ? $"Forward to {peer}: FAILED - {result.Failure}"
                : $"Forward to {peer}: sent {result.Sent}, received {result.Received}";

            _sessions.SendRaw(context.PortNum, context.Callsign, $"\r{summary}\r");

            // The console that asked for this may be closed by the time the
            // exchange ends, so the outcome is also written to the log.
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = peer,
                PortNum = portNum,
                Message = summary,
            });

            SendPrompt(context);
        }
        catch (Exception ex)
        {
            _sessions.SendRaw(context.PortNum, context.Callsign,
                $"\rForward to {peer} failed: {ex.Message}\r");
            SendPrompt(context);
        }
    }
}
