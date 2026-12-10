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
    private void HandleConnect(StationContext context, string[] parts)
    {
        if (parts.Length < 2)
        {
            Send(context, "Usage: C <callsign>, or C <port> <callsign> to use one port.");
            SendPrompt(context);
            return;
        }

        // "C 3 GB7AAA" forces the call onto port 3. Plain "C GB7AAA" keeps
        // the NET/ROM route, then the ACTIVE VARA channel.
        bool forced = parts.Length > 2 && int.TryParse(parts[1], out _);

        int forcedPort = 0;
        string target;

        if (forced)
        {
            forcedPort = int.Parse(parts[1]);
            target = parts[2].ToUpperInvariant();
        }
        else
        {
            target = parts[1].ToUpperInvariant();
        }

        if (context.Mode != StationMode.Node)
        {
            Send(context, "You are already connected elsewhere.");
            SendPrompt(context);
            return;
        }

        PortConfig? only = null;

        if (forced)
        {
            only = _config().Ports.FirstOrDefault(p => p.PortNum == forcedPort);

            if (only is null)
            {
                Send(context, $"No port {forcedPort}. Use PORTS to list them.");
                SendPrompt(context);
                return;
            }

            if (Ports is null || !Ports.IsPortRunning(forcedPort))
            {
                string why = _runtime.FindPort(forcedPort)?.StatusMessage ?? "no reason given";
                Send(context, $"Port {forcedPort} is not running: {why}.");
                SendPrompt(context);
                return;
            }
        }
        else if (NetRom is null)
        {
            Send(context, "NET/ROM is not running on this node.");
            SendPrompt(context);
            return;
        }

        // Transition to connecting immediately so the station can type BYE
        // to cancel. The actual connect runs in the background.
        context.Mode = StationMode.Connecting;
        context.ConnectCts = new CancellationTokenSource();
        Send(context, forced
            ? $"Connecting to {target} on {only!.Id} (port {only.PortNum})..."
            : $"Connecting to {target}...");
        SendPrompt(context);

        _ = ConnectAndBridgeAsync(context, target, only);
    }

    private async Task ConnectAndBridgeAsync(StationContext context, string target, PortConfig? forced = null)
    {
        try
        {
            // A forced call uses the named port and neither NET/ROM nor the
            // VARA ACTIVE choice, so a local station can be called on VHF while
            // an HF channel is listening.
            if (forced is not null)
            {
                await ConnectOnPortAsync(context, target, forced,
                        $"Calling {target} on {forced.Id} (port {forced.PortNum}).").ConfigureAwait(false);
                return;
            }

            // A station with no NET/ROM route may still be reachable on a VARA
            // channel. The ACTIVE channel is preferred; a listening STANDBY is
            // used when the ACTIVE one is busy or down.
            if (NetRom is not null && !NetRom.HasRoute(target))
            {
                PortConfig? channel = VaraChannels.ChooseForOutbound(
                    _config().Ports,
                    port => Ports?.VaraStatus(port) ?? VaraChannelStatus.Down,
                    out string why);

                if (channel is not null)
                {
                    string whyLine = $"No NET/ROM route to {target}. Calling on {channel.Id} " +
                                      $"(port {channel.PortNum}): {why}.";
                    await ConnectOnPortAsync(context, target, channel, whyLine).ConfigureAwait(false);
                    return;
                }
            }

            if (NetRom is null)
            {
                Send(context, "NET/ROM is not running on this node.");
                context.Mode = StationMode.Node;
                SendPrompt(context);
                return;
            }

            var circuit = await NetRom
                .ConnectAsync(target, context.Callsign, context.ConnectCts?.Token ?? CancellationToken.None)
                .ConfigureAwait(false);

            // The station may have cancelled (typed BYE) while we connected.
            if (context.Mode != StationMode.Connecting)
            {
                circuit.Disconnect();
                return;
            }

            BridgeCircuit(context, circuit, target);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the station via BYE or timeout — nothing to report.
            if (context.Mode == StationMode.Connecting)
            {
                context.Mode = StationMode.Node;
                Send(context, "Connect cancelled.");
                SendPrompt(context);
            }
        }
        catch (Exception ex)
        {
            if (context.Mode != StationMode.Connecting) return;

            context.Mode = StationMode.Node;
            context.ConnectCts?.Dispose();
            context.ConnectCts = null;

            string msg = ex switch
            {
                InvalidOperationException io => io.Message,
                IOException ioe => ioe.Message,
                _ => ex.Message,
            };

            Send(context, $"Connect failed: {msg}");
            SendPrompt(context);
        }
    }

    /// <summary>
    /// Calls a station on one port and bridges the console to the AX.25
    /// session. Either way in - a forced port or a chosen VARA channel - the
    /// session layer is the same one every other port uses.
    /// </summary>
    private async Task ConnectOnPortAsync(
        StationContext context, string target, PortConfig channel, string whyLine)
    {
        Send(context, whyLine);

        Ax25Session session = await _sessions
            .ConnectAsync(channel.PortNum, target, context.ConnectCts?.Token ?? CancellationToken.None)
            .ConfigureAwait(false);

        if (context.Mode != StationMode.Connecting)
        {
            _sessions.Disconnect(channel.PortNum, target, "Cancelled by the operator");
            return;
        }

        context.Mode = StationMode.Connected;
        context.ConnectCts?.Dispose();
        context.ConnectCts = null;
        context.ConnectedSession = session;
        context.ConnectedRemote = target;

        session.AttachConsumerWithReplay((_, signal) =>
        {
            switch (signal)
            {
                case DataLinkDataIndication data:
                    _sessions.SendRaw(context.PortNum, context.Callsign,
                        System.Text.Encoding.ASCII.GetString(data.Info.Span));
                    break;

                case DataLinkDisconnectIndication:
                {
                    bool wasLive;

                    lock (_gate)
                    {
                        wasLive = ReferenceEquals(context.ConnectedSession, session);
                        context.Mode = StationMode.Node;
                        context.ConnectedSession = null;
                        context.ConnectedRemote = null;
                    }

                    if (!wasLive) return;

                    Send(context, $"{target} disconnected.");
                    SendPrompt(context);
                    break;
                }
            }
        });

        _sessions.SendRaw(context.PortNum, context.Callsign,
            $"\rConnected to {target} on {channel.Id} (port {channel.PortNum}). " +
            $"Type BYE to return to {_runtime.Identity.NodeCall}.\r\r");
    }

    private void BridgeCircuit(StationContext context, NetRomCircuit circuit, string target)
    {
        context.Mode = StationMode.Connected;
        context.ConnectedCircuit = circuit;
        context.ConnectCts?.Dispose();
        context.ConnectCts = null;

        // Pipe received data from the circuit back to the station.
        Action<ReadOnlyMemory<byte>> onData = null!;
        onData = data =>
        {
            if (context.Mode != StationMode.Connected) return;
            string text = System.Text.Encoding.ASCII.GetString(data.Span);
            _sessions.SendRaw(context.PortNum, context.Callsign, text);
        };
        circuit.DataReceived += onData;

        // Tear down cleanly when the circuit closes.
        Action<NetRomCircuitCloseReason> onClose = null!;
        onClose = reason =>
        {
            circuit.DataReceived -= onData;
            lock (_gate)
            {
                context.Mode = StationMode.Node;
                context.ConnectedCircuit = null;
                _circuitSessions.Remove((context.PortNum, context.Callsign));
            }
            _sessions.SendRaw(context.PortNum, context.Callsign, $"\rCircuit to {target} closed: {reason}.\r");
            Send(context, $"{_runtime.Identity.NodeCall} out.");
            SendPrompt(context);
        };
        circuit.Closed += onClose;

        lock (_gate)
            _circuitSessions[(context.PortNum, context.Callsign)] = (circuit, onClose);

        // Tell the station it is through.
        _sessions.SendRaw(context.PortNum, context.Callsign,
            $"\rConnected to {target}. Type BYE to return to {_runtime.Identity.NodeCall}.\r\r");
    }
}
