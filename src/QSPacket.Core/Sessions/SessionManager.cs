using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.Core;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;

namespace QSPacket.Core.Sessions;

/// <summary>
/// Owns the node's AX.25 sessions and decides who is allowed to connect.
/// <para>
/// This is where the access policy finally takes effect. Until now the licence
/// database could answer questions that nothing asked; here, an inbound
/// connection is checked <b>before</b> the station is admitted, and a refusal
/// disconnects the link rather than leaving a half-open connection.
/// </para>
/// <para>
/// The check happens on <c>SessionAccepted</c>, which AX.25 raises once the
/// handshake completes. That is a fraction of a second after the caller's
/// callsign becomes known, and the link is torn down immediately on refusal, so
/// the cost of the library accepting first is one UA frame on the air — not a
/// usable connection.
/// </para>
/// </summary>
public sealed class SessionManager : IAsyncDisposable
{
    private readonly NodeRuntime _runtime;
    private readonly AccessPolicy? _policy;
    private readonly Func<int, PortConfig?> _portLookup;

    private readonly Dictionary<int, PortSessions> _ports = [];

    /// <summary>"port|CALL" keys of sessions this node opened itself.</summary>
    private readonly HashSet<string> _outboundSessions = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    /// <param name="runtime">Where sessions and users are published.</param>
    /// <param name="policy">
    /// The access policy. Null means no licence checking: every station is
    /// admitted. That is deliberate for a node with no database configured, and
    /// it is reported rather than hidden.
    /// </param>
    /// <param name="portLookup">Finds a port's configuration by number.</param>
    public SessionManager(
        NodeRuntime runtime,
        AccessPolicy? policy,
        Func<int, PortConfig?> portLookup)
    {
        _runtime = runtime;
        _policy = policy;
        _portLookup = portLookup;
    }

    /// <summary>True when connections are actually being licence-checked.</summary>
    public bool IsEnforcing => _policy is not null;

    /// <summary>Raised when a station is admitted or refused, for the log.</summary>
    public event EventHandler<ConnectionDecisionEventArgs>? ConnectionDecided;

    /// <summary>
    /// Raised when an admitted station sends a line of input. The node's
    /// command handler subscribes here.
    /// </summary>
    public event EventHandler<SessionInputEventArgs>? InputReceived;

    /// <summary>
    /// Raised for every upper-layer payload on a connected session, preserving
    /// the PID and bytes. NET/ROM (PID 0xCF) arrives here without being decoded
    /// as text, so the routing layer can consume it.
    /// </summary>
    public event EventHandler<SessionLayer3DataEventArgs>? Layer3DataReceived;

    /// <summary>Raised when a session ends, however it ended.</summary>
    public event EventHandler<SessionClosedEventArgs>? SessionClosed;

    /// <summary>How many sessions are live across all ports.</summary>
    public int ActiveSessionCount => _ports.Values.Sum(p => p.Sessions.Count);

    /// <summary>How many ports have the session layer attached.</summary>
    public int ActivePortCount => _ports.Count;

    // ------------------------------------------------------------------ attach

    public async Task AttachAsync(
        int portNum,
        IPortTransport transport,
        string nodeCall,
        CancellationToken cancellationToken = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SessionManager));

        var port = _portLookup(portNum);
        if (port is null) return;

        var options = new Ax25ListenerOptions
        {
            MyCall = Callsign.Parse(nodeCall),
            PortName = port.Id,
            K = port.MaxFrame ?? 4,
        };

        var listener = new Ax25Listener(transport.AsAx25Transport(), options);

        var entry = new PortSessions(portNum, port, listener);
        _ports[portNum] = entry;

        listener.SessionAccepted += async (_, e) =>
            await OnSessionAcceptedAsync(portNum, port, e.Session);

        await listener.StartAsync(cancellationToken);
    }

    /// <summary>
    /// Adds a callsign this node answers for, alongside the node call: the way
    /// an application (BBS, chat) is reached by dialling its own SSID.
    /// <para>
    /// The alias is refcounted by the session layer, so registering the same
    /// callsign twice is harmless, and a live session keeps running when it is
    /// removed.
    /// </para>
    /// </summary>
    /// <returns>False when the port has no listener or the callsign is unusable.</returns>
    public bool AddLocalAlias(int portNum, string callsign)
    {
        if (_disposed) return false;
        if (!_ports.TryGetValue(portNum, out var entry)) return false;

        try
        {
            entry.Listener.AddLocalAlias(Callsign.Parse(callsign));
            return true;
        }
        catch (Exception)
        {
            // A malformed application callsign is a configuration fault, not a
            // reason to bring the port down; the caller reports it.
            return false;
        }
    }

    // -------------------------------------------------------------- the gate

    private async Task OnSessionAcceptedAsync(int portNum, PortConfig port, Ax25Session session)
    {
        string remote = session.Context.Remote.ToString();
        string remoteBare = LicenseDatabase.Bare(remote);

        // No policy configured: admit, and say so once so the sysop knows the
        // node is not checking anyone.
        if (_policy is null)
        {
            Admit(portNum, port, session, remote,
                "No licence database is configured, so no licence check was made.");

            return;
        }

        AccessDecision decision;
        try
        {
            decision = await _policy.CheckAsync(remote, port);
        }
        catch (Exception ex)
        {
            // A policy that throws must not admit the caller. Fail closed.
            Refuse(portNum, port, session, remote,
                $"The access check failed ({ex.Message}), so the connection was refused.");

            return;
        }

        if (decision.IsAllowed)
        {
            Admit(portNum, port, session, remote, decision.Reason);
            return;
        }

        Refuse(portNum, port, session, remote, decision.Reason);
    }

    private void Admit(int portNum, PortConfig port, Ax25Session session, string remote, string reason)
    {
        var entry = _ports[portNum];
        entry.Sessions[remote] = session;

        session.Context.AcceptIncoming = true;

        // Watch the session for data and for its end.
        session.AttachConsumerWithReplay((_, signal) => OnDataLinkSignal(portNum, port, session, remote, signal));

        _runtime.AddUser(new UserSession
        {
            Call = LicenseDatabase.Bare(remote),
            Port = portNum,
            PortId = port.Id,
            Mode = "Node",
        });

        _runtime.AddOrUpdateLink(new LinkStatus
        {
            RemoteCall = LicenseDatabase.Bare(remote),
            LocalCall = session.Context.Local.ToString(),
            Port = portNum,
            PortId = port.Id,
            State = "Connected",
        });

        ConnectionDecided?.Invoke(this, new ConnectionDecisionEventArgs
        {
            PortNum = portNum,
            PortId = port.Id,
            Callsign = remote,
            Local = session.Context.Local.ToString(),
            IsAllowed = true,
            Reason = reason,
        });
    }

    private void Refuse(int portNum, PortConfig port, Ax25Session session, string remote, string reason)
    {
        ConnectionDecided?.Invoke(this, new ConnectionDecisionEventArgs
        {
            PortNum = portNum,
            PortId = port.Id,
            Callsign = remote,
            Local = session.Context.Local.ToString(),
            IsAllowed = false,
            Reason = reason,
        });

        try
        {
            // Ask the session to disconnect. The link is already up at the
            // AX.25 level, so this is the only way to end it from here, and it
            // happens immediately rather than after a timeout.
            session.PostEvent(new DlDisconnectRequest());
        }
        catch (Exception)
        {
            // A session that will not accept a disconnect request is already
            // unusable; nothing further to do.
        }
    }

    // ------------------------------------------------------------- data path

    private void OnDataLinkSignal(
        int portNum, PortConfig port, Ax25Session session, string remote, DataLinkSignal signal)
    {
        switch (signal)
        {
            case DataLinkDataIndication data:
            {
                // Notify L3 consumers first. The NET/ROM service subscribes
                // to this and only acts on PID 0xCF, ignoring ordinary text.
                Layer3DataReceived?.Invoke(this, new SessionLayer3DataEventArgs
                {
                    PortNum = portNum,
                    Callsign = LicenseDatabase.Bare(remote),
                    Remote = remote,
                    Pid = data.Pid,
                    Info = data.Info,
                    Session = session,
                });

                // Only PID 0xF0 is treated as node-console text. NET/ROM and
                // other L3 payloads are decoded elsewhere.
                if (data.Pid != Ax25Pid.NoLayer3) break;

                string text = System.Text.Encoding.ASCII.GetString(data.Info.Span);

                InputReceived?.Invoke(this, new SessionInputEventArgs
                {
                    PortNum = portNum,
                    Callsign = LicenseDatabase.Bare(remote),
                    Remote = remote,
                    Text = text,
                    Session = session,
                });
                break;
            }

            case DataLinkDisconnectIndication:
                EndSession(portNum, remote, "Disconnected by the far end");
                break;

            case DataLinkErrorIndication error:
                EndSession(portNum, remote, $"Link error: {error.Code}");
                break;

            case DataLinkResetIndication reset:
                EndSession(portNum, remote, $"Link reset, {reset.QueuedDiscarded} frames discarded");
                break;
        }
    }

    private void EndSession(int portNum, string remote, string reason)
    {
        if (!_ports.TryGetValue(portNum, out var entry)) return;

        entry.Sessions.Remove(remote);
        _outboundSessions.Remove(SessionKey(portNum, remote));

        _runtime.RemoveUser(portNum, LicenseDatabase.Bare(remote));
        _runtime.RemoveLink(remote, portNum);

        SessionClosed?.Invoke(this, new SessionClosedEventArgs
        {
            PortNum = portNum,
            Callsign = LicenseDatabase.Bare(remote),
            Remote = remote,
            Reason = reason,
        });
    }

    // ---------------------------------------------------------------- sending

    /// <summary>
    /// Opens an outbound AX.25 session to a remote station. The caller must
    /// have already checked access; this method does not gate.
    /// <para>
    /// If a session to this callsign already exists on this port, the existing
    /// session is returned rather than opening a duplicate link.
    /// </para>
    /// </summary>
    public async Task<Ax25Session> ConnectAsync(
        int portNum,
        string remoteCall,
        CancellationToken cancellationToken = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SessionManager));

        if (!_ports.TryGetValue(portNum, out var entry))
        {
            // A caller asked for a station on a port that has no AX.25 listener:
            // a console "C 1 W1ABC" on a port that is not attached, or any
            // outbound call that cannot be placed. It is a failed connect, and
            // the assistant's rule counts it here, once, for every caller.
            _runtime.NoteConnectFailure();
            throw new InvalidOperationException($"No AX.25 listener is attached to port {portNum}.");
        }

        var remote = Callsign.Parse(remoteCall);
        string key = remote.ToString();

        if (entry.Sessions.TryGetValue(key, out var current) &&
            current.CurrentState.Equals("Connected", StringComparison.OrdinalIgnoreCase))
            return current;

        // The call is marked as this node's own before it is dialled. An AX.25
        // session reports itself connected while the handshake is still running,
        // which is earlier than TrackOutboundSession: without this, the node saw
        // its own call arrive and greeted the far end with its welcome text. A
        // forwarding peer took that text for protocol and the exchange failed.
        string dialling = SessionKey(portNum, key);
        _outboundSessions.Add(dialling);

        Ax25Session session;

        try
        {
            session = await entry.Listener.ConnectAsync(remote, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The operator typed BYE, or the connect timed out. A cancelled
            // attempt is not a station that would not answer, so it is not a
            // failed connect for the rule to count.
            _outboundSessions.Remove(dialling);
            throw;
        }
        catch
        {
            // Every outbound path comes through here: the console's C command,
            // an RF caller's C, forwarding, NET/ROM and the desktop Connect bar.
            _outboundSessions.Remove(dialling);
            _runtime.NoteConnectFailure();
            throw;
        }

        TrackOutboundSession(entry, session);
        return session;
    }

    private void TrackOutboundSession(PortSessions entry, Ax25Session session)
    {
        string remote = session.Context.Remote.ToString();
        entry.Sessions[remote] = session;
        // The full call, SSID included: network service calls it on with the
        // session's own remote, and two SSIDs of one station are two sessions.
        _outboundSessions.Add(SessionKey(entry.PortNum, remote));
        session.AttachConsumerWithReplay((_, signal) =>
            OnDataLinkSignal(entry.PortNum, entry.Config, session, remote, signal));

        _runtime.AddOrUpdateLink(new LinkStatus
        {
            RemoteCall = remote,
            LocalCall = session.Context.Local.ToString(),
            Port = entry.PortNum,
            PortId = entry.Config.Id,
            State = "Connected",
        });
    }

    /// <summary>
    /// Finds the live session for a station on a port. The gateway needs it
    /// because it attaches its own byte consumer, and the command server knows
    /// the station by bare callsign while the session is keyed by the full one.
    /// </summary>
    public Ax25Session? FindSession(int portNum, string callsign)
    {
        if (!_ports.TryGetValue(portNum, out var entry)) return null;
        if (entry.Sessions.TryGetValue(callsign, out var exact)) return exact;

        string bare = LicenseDatabase.Bare(callsign);
        foreach (var (remote, session) in entry.Sessions)
            if (LicenseDatabase.Bare(remote).Equals(bare, StringComparison.OrdinalIgnoreCase))
                return session;

        return null;
    }

    /// <summary>Sends an arbitrary Layer-3 payload over an established session.</summary>
    public bool SendLayer3(int portNum, Ax25Session session, ReadOnlyMemory<byte> payload, byte pid)
    {
        if (!_ports.TryGetValue(portNum, out var entry)) return false;
        string remote = session.Context.Remote.ToString();
        if (!entry.Sessions.TryGetValue(remote, out var current) || !ReferenceEquals(current, session))
            return false;

        try
        {
            entry.Listener.SendData(session, payload, pid);
            return true;
        }
        catch (Exception ex)
        {
            SendFailed?.Invoke(this, new SendFailedEventArgs
            {
                PortNum = portNum,
                Callsign = remote,
                Reason = ex.Message,
            });
            return false;
        }
    }

    /// <summary>
    /// Sends raw bytes on an established session, adding nothing.
    /// <para>
    /// The YAPP file transfer needs this: its frames are binary and each one is
    /// meant to leave as a single transmission of its own, which a text path
    /// would mangle.
    /// </para>
    /// </summary>
    public bool SendBytes(int portNum, string remote, ReadOnlyMemory<byte> payload)
    {
        if (!_ports.TryGetValue(portNum, out var entry)) return false;
        if (!entry.Sessions.TryGetValue(remote, out var session)) return false;

        return SendLayer3(portNum, session, payload, Ax25Pid.NoLayer3);
    }

    /// <summary>Sends a line of text to a connected station, adding the CR that the
    /// node's command surface expects.
    /// </summary>
    /// <returns>True when the line was handed to the session.</returns>
    public bool SendLine(int portNum, string remote, string text) =>
        SendRaw(portNum, remote, text + "\r");

    /// <summary>
    /// Sends text exactly as given, with nothing appended.
    /// <para>
    /// Needed for character echo and for the prompt: appending a carriage
    /// return to each echoed character would put every keystroke on its own
    /// line, which is not what a terminal does and looks broken to the operator.
    /// </para>
    /// </summary>
    public bool SendRaw(int portNum, string remote, string text)
    {
        if (!_ports.TryGetValue(portNum, out var entry)) return false;
        if (!entry.Sessions.TryGetValue(remote, out var session)) return false;

        try
        {
            entry.Listener.SendData(
                session,
                System.Text.Encoding.ASCII.GetBytes(text),
                Ax25Pid.NoLayer3);
            return true;
        }
        catch (Exception ex)
        {
            // A send on a session that has just gone is not worth raising, but
            // it must not be silent either: a node that quietly stops talking
            // to a station is the hardest kind of fault to diagnose.
            SendFailed?.Invoke(this, new SendFailedEventArgs
            {
                PortNum = portNum,
                Callsign = remote,
                Reason = ex.Message,
            });
            return false;
        }
    }

    /// <summary>Raised when a send to a station fails.</summary>
    public event EventHandler<SendFailedEventArgs>? SendFailed;

    /// <summary>
    /// True when this node opened the session rather than a station dialling in.
    /// <para>
    /// The node's command surface answers stations that connect to it. A session
    /// the node itself opened is a conversation with a remote station, so its
    /// text belongs to whoever is typing, not to the command processor.
    /// </para>
    /// </summary>
    public bool IsOutboundSession(int portNum, string remote) =>
        _outboundSessions.Contains(SessionKey(portNum, remote));

    private static string SessionKey(int portNum, string remote) =>
        $"{portNum}|{remote.ToUpperInvariant()}";

    /// <summary>
    /// True when any port holds a live session with this station.
    /// <para>
    /// The scheduled forward asks this before it dials a peer: two sessions to
    /// the same BBS at once would both offer the same mail, and the peer would
    /// keep the first one only, so the exchange would look corrupt from both
    /// ends.
    /// </para>
    /// </summary>
    public bool HasSessionTo(string callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign)) return false;
        return _ports.Values.Any(p => p.Sessions.ContainsKey(callsign.Trim()));
    }

    /// <summary>Ends a session from the node's side.</summary>
    public void Disconnect(int portNum, string remote, string reason = "Disconnected by the node")
    {
        if (!_ports.TryGetValue(portNum, out var entry)) return;
        if (!entry.Sessions.TryGetValue(remote, out var session)) return;

        try { session.PostEvent(new DlDisconnectRequest()); }
        catch { /* already gone */ }

        EndSession(portNum, remote, reason);
    }

    // ----------------------------------------------------------------- teardown

    public async Task DetachAllAsync()
    {
        foreach (var entry in _ports.Values)
        {
            try { await entry.Listener.StopAsync(); }
            catch { /* shutting down anyway */ }

            await entry.Listener.DisposeAsync();
        }

        _ports.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await DetachAllAsync();
    }

    private sealed class PortSessions(int portNum, PortConfig config, Ax25Listener listener)
    {
        public int PortNum { get; } = portNum;
        public PortConfig Config { get; } = config;
        public Ax25Listener Listener { get; } = listener;

        /// <summary>Live sessions on this port, keyed by the remote callsign.</summary>
        public Dictionary<string, Ax25Session> Sessions { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>A station was admitted or refused.</summary>
public sealed class ConnectionDecisionEventArgs : EventArgs
{
    public required int PortNum { get; init; }
    public required string PortId { get; init; }
    public required string Callsign { get; init; }

    /// <summary>
    /// The callsign the station dialled: the node call, or an application's.
    /// Empty when the session layer could not report it.
    /// </summary>
    public string Local { get; init; } = "";

    public required bool IsAllowed { get; init; }

    /// <summary>Why, phrased for a sysop.</summary>
    public required string Reason { get; init; }
}

/// <summary>A connected station sent something.</summary>
public sealed class SessionInputEventArgs : EventArgs
{
    public required int PortNum { get; init; }
    /// <summary>The full remote callsign, SSID included.</summary>
    public required string Remote { get; init; }

    public required string Callsign { get; init; }
    public required string Text { get; init; }
    public required Ax25Session Session { get; init; }
}

/// <summary>A Layer-3 payload delivered by an AX.25 session, preserving the PID.</summary>
public sealed class SessionLayer3DataEventArgs : EventArgs
{
    public required int PortNum { get; init; }
    /// <summary>The full remote callsign, SSID included.</summary>
    public required string Remote { get; init; }

    public required string Callsign { get; init; }
    public required byte Pid { get; init; }
    public required ReadOnlyMemory<byte> Info { get; init; }
    public required Ax25Session Session { get; init; }
}

/// <summary>A session ended.</summary>
public sealed class SessionClosedEventArgs : EventArgs
{
    public required int PortNum { get; init; }

    /// <summary>The full remote callsign, SSID included.</summary>
    public required string Remote { get; init; }

    public required string Callsign { get; init; }
    public required string Reason { get; init; }
}

/// <summary>A send to a station failed.</summary>
public sealed class SendFailedEventArgs : EventArgs
{
    public required int PortNum { get; init; }
    public required string Callsign { get; init; }
    public required string Reason { get; init; }
}

