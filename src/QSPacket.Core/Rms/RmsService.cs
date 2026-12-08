using System.Text;
using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.Core;
using QSPacket.Core.Bbs;
using QSPacket.Core.Sessions;

namespace QSPacket.Core.Rms;

/// <summary>
/// The Winlink RMS application's live side: it takes over a connection that
/// dialled the gateway callsign and drives an <see cref="RmsExchange"/> over the
/// AX.25 session.
/// <para>
/// It attaches its own consumer to the session rather than using the node's
/// text path. B2F is binary - compressed blocks, checksums and attachments - so
/// decoding it as ASCII text, as the command surface does, would corrupt it.
/// The node's command handler ignores the station while it is in this mode.
/// </para>
/// </summary>
public sealed class RmsService
{
    private readonly BbsStore _store;
    private readonly Func<IReadOnlyList<string>> _humanPage;
    private readonly Action<string>? _log;

    /// <param name="store">Where mail waits and where accepted mail is filed.</param>
    /// <param name="callsign">The gateway's callsign (the RMS application slot).</param>
    /// <param name="humanPage">
    /// What a person gets instead of a protocol session. Read live, so a sysop
    /// who changes the access key sees the page change without a restart.
    /// </param>
    public RmsService(
        BbsStore store,
        string callsign,
        Func<IReadOnlyList<string>> humanPage,
        Action<string>? log = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _humanPage = humanPage ?? throw new ArgumentNullException(nameof(humanPage));
        _log = log;

        if (string.IsNullOrWhiteSpace(callsign))
            throw new ArgumentException("The gateway callsign is required.", nameof(callsign));

        Callsign = callsign.Trim().ToUpperInvariant();
    }

    /// <summary>The callsign this gateway answers on.</summary>
    public string Callsign { get; }

    /// <summary>Starts serving one station. The returned connection owns the link.</summary>
    public RmsConnection Begin(
        SessionManager sessions, int portNum, string remote, Ax25Session session) =>
        new(this, sessions, portNum, remote, session);

    internal RmsExchange CreateExchange(string remote) =>
        new(_store, Callsign, remote, _humanPage);

    internal void Log(string message) => _log?.Invoke(message);
}

/// <summary>
/// One station's RMS session: sends the SID as soon as the link is up, feeds
/// every inbound byte to the exchange, and closes the link when the exchange
/// says it is done.
/// </summary>
public sealed class RmsConnection
{
    private readonly RmsService _owner;
    private readonly SessionManager _sessions;
    private readonly int _portNum;
    private readonly string _remote;
    private readonly Ax25Session _session;
    private readonly RmsExchange _exchange;

    // FBB is a single-threaded state machine; inbound I-frames can arrive while
    // an accept is still being written, so every feed is serialised.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closed;

    internal RmsConnection(
        RmsService owner, SessionManager sessions, int portNum, string remote, Ax25Session session)
    {
        _owner = owner;
        _sessions = sessions;
        _portNum = portNum;
        _remote = remote;
        _session = session;
        _exchange = owner.CreateExchange(remote);
    }

    /// <summary>Completes when the link has been released.</summary>
    public Task Completion => _done.Task;

    /// <summary>The protocol state, for tests and the sysop's log.</summary>
    public RmsExchange Exchange => _exchange;

    /// <summary>Starts the gateway speaking first, and subscribes to the link.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _session.AttachConsumerWithReplay((_, signal) =>
            {
                switch (signal)
                {
                    case DataLinkDataIndication data:
                        _ = FeedAsync(data.Info, cancellationToken);
                        break;

                    case DataLinkDisconnectIndication:
                        Close("Disconnected by the far end");
                        break;

                    case DataLinkErrorIndication error:
                        Close($"Link error: {error.Code}");
                        break;
                }
            });

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var opening = await _exchange.StartAsync(cancellationToken).ConfigureAwait(false);

                // Send the SID while still holding the gate. Releasing first
                // would let a reply to an already-queued I-frame overtake it on
                // the wire, and the peer would start before it heard who we are.
                Send(opening.Chunks);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex)
        {
            Close($"RMS start failed: {ex.Message}");
        }
    }

    private async Task FeedAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (_closed) return;

        RmsUpdate? update = null;
        Exception? failure = null;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A Close may have run while this feed waited for the gate.
            if (_closed) return;

            update = await _exchange.ReceiveAsync(data, cancellationToken).ConfigureAwait(false);

            // Writes happen inside the gate so the wire keeps protocol order:
            // two feeds in flight must not answer out of turn.
            Send(update.Chunks);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _gate.Release();
        }

        if (failure is not null)
        {
            Close($"RMS session failed: {failure.Message}");
            return;
        }

        if (update!.IsHuman)
        {
            _owner.Log($"{_remote} connected to {_owner.Callsign} RMS as a person; sent the gateway page.");
            Close("RMS page sent");
            return;
        }

        if (update.Complete)
            Close(update.Failure ?? "B2F complete");
    }

    private void Send(IReadOnlyList<byte[]> chunks)
    {
        foreach (byte[] chunk in chunks)
            _sessions.SendLayer3(_portNum, _session, chunk, Ax25Pid.NoLayer3);
    }

    private void Close(string reason)
    {
        if (_closed) return;
        _closed = true;

        var exchange = _exchange;
        _owner.Log(exchange.IsHuman
            ? $"{_remote} left {_owner.Callsign} RMS"
            : $"RMS {_owner.Callsign} with {_remote}: {exchange.Sent} sent, " +
              $"{exchange.Received} received" +
              (exchange.Failure is null ? "" : $" ({exchange.Failure})"));

        _sessions.Disconnect(_portNum, _remote, reason);
        _done.TrySetResult();
    }
}
