using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.Fbb;
using QSPacket.Core.Sessions;

namespace QSPacket.Core.Bbs;

/// <summary>
/// Drives a single FBB B2F forwarding exchange over a live AX.25 session.
/// <para>
/// Connects the Packet.Fbb sans-I/O state machine to a real AX.25 link via
/// the SessionManager. Thread-safe for single send + single receive.
/// </para>
/// <para>
/// In FBB the <b>answerer</b> speaks first: it sends its SID as soon as the call
/// is connected, and the caller replies. A caller that sits waiting for a SID
/// that never comes is therefore a stall, not a slow transfer, and it is ended
/// with a reason rather than left open: an exchange that is silent for
/// <see cref="DefaultStallTimeout"/> is finished as a failure and the reason is
/// written to the log.
/// </para>
/// <para>
/// One exchange, one listener, and it goes when the exchange ends. A listener
/// left behind stays subscribed to the session's signals, so the next exchange
/// on the same link is fed to both of them and every block is handled twice.
/// </para>
/// </summary>
public sealed class BbsForwardingExchange
{
    /// <summary>How long a peer may be silent before the exchange is given up.</summary>
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(20);

    private readonly BbsForwardingService _owner;
    private readonly BbsForwardingService.BbsForwardSession _forward;
    private readonly Ax25Session _ax25;
    private readonly SessionManager _sessions;
    private readonly int _portNum;
    private readonly Action<string>? _log;
    private readonly TimeSpan _stallTimeout;
    private readonly TaskCompletionSource<BbsForwardResult> _done = new();

    /// <summary>When bytes last moved in either direction.</summary>
    private DateTimeOffset _lastActivity = DateTimeOffset.UtcNow;

    /// <summary>The block last taken in, to spot a second delivery of it.</summary>
    private ReadOnlyMemory<byte> _lastChunk = ReadOnlyMemory<byte>.Empty;
    private DateTimeOffset _lastChunkAt = DateTimeOffset.MinValue;
    private int _repeatedChunks;

    /// <summary>
    /// How soon the same block counts as a repeat rather than new text. A
    /// replayed block follows the live one at once; a peer that really sends
    /// the same proposal again has usually waited for an answer first.
    /// </summary>
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(2);

    public BbsForwardingService.BbsForwardSession ForwardSession => _forward;
    public Task<BbsForwardResult> Completion => _done.Task;

    /// <summary>
    /// Creates and starts an exchange. The <b>answerer</b> is the side the call
    /// arrived at, and it sends its SID first; the caller waits for that SID and
    /// then replies. Both sides must pick the role from who dialled whom, or
    /// each waits for the other and the session sits silent.
    /// </summary>
    public BbsForwardingExchange(
        BbsForwardingService owner,
        string peer,
        int portNum,
        Ax25Session ax25,
        SessionManager sessions,
        Action<string>? log = null,
        TimeSpan? stallTimeout = null,
        FbbRole role = FbbRole.Caller)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _forward = owner.Begin(peer, role);
        _ax25 = ax25 ?? throw new ArgumentNullException(nameof(ax25));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _portNum = portNum;
        _log = log;
        _stallTimeout = stallTimeout ?? DefaultStallTimeout;
    }

    /// <summary>Starts the exchange. Returns the completion task.</summary>
    public async Task<BbsForwardResult> StartAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Listen before speaking. The answerer sends its SID the moment the
            // call connects, which can be before the first block has gone out;
            // a consumer attached after sending would miss it and then wait for
            // an answer that had already arrived.
            _ax25.AttachConsumerWithReplay(OnSignal);

            // Start the FBB protocol.
            var outgoing = await _forward.StartAsync(cancellationToken).ConfigureAwait(false);

            _log?.Invoke(
                $"Forwarding with {_forward.Peer}: connected as {_forward.Role.ToString().ToLowerInvariant()}, " +
                $"{outgoing.Count} opening block(s).");

            await SendAllAsync(outgoing, cancellationToken).ConfigureAwait(false);

            // Start a background loop that checks completion.
            _ = MonitorAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _done.TrySetException(ex);
        }

        try
        {
            return await _done.Task.ConfigureAwait(false);
        }
        finally
        {
            // Stop listening. The session outlives this exchange (it is closed
            // just after), and a listener left on it would feed the next
            // exchange's blocks a second time.
            _ax25.DataLinkSignalEmitted -= OnSignal;
        }
    }

    /// <summary>One inbound signal from the session.</summary>
    private void OnSignal(object? sender, DataLinkSignal signal)
    {
        // The exchange is over: nothing more belongs to it, even if the session
        // still reports what the next exchange is doing.
        if (_done.Task.IsCompleted) return;

        if (signal is DataLinkDataIndication data)
        {
            // A block that came in before the listener attached is replayed and
            // also delivered live, so the same bytes arrive twice and every
            // proposal is answered twice. Take each block once.
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now - _lastChunkAt < RepeatWindow &&
                data.Info.Span.SequenceEqual(_lastChunk.Span))
            {
                _repeatedChunks++;
                return;
            }

            // Copied: the session may hand the same buffer out again.
            _lastChunk = data.Info.ToArray();
            _lastChunkAt = now;
            _lastActivity = now;
            _ = FeedInnerAsync(data.Info, CancellationToken.None);
        }
        else if (signal is DataLinkDisconnectIndication or DataLinkErrorIndication)
        {
            _done.TrySetResult(_forward.Result);
        }
    }

    private async Task FeedInnerAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await _forward.ReceiveAsync(data, cancellationToken).ConfigureAwait(false);
            _lastActivity = DateTimeOffset.UtcNow;
            _log?.Invoke(
                $"Forwarding with {_forward.Peer}: received {data.Length} byte(s), " +
                $"replying with {reply.Count} block(s).");
            await SendAllAsync(reply, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            // B2F rejection is terminal.
            _done.TrySetResult(_forward.Result);
        }
        catch (Exception ex)
        {
            _done.TrySetException(ex);
        }
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        // Poll completion because the forward session's terminal FbbSessionOver
        // action fires inside AdvanceAsync, which was called from FeedInnerAsync.
        while (!_forward.IsComplete && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);

            if (DateTimeOffset.UtcNow - _lastActivity < _stallTimeout) continue;

            // Nothing came back. Say so: this is the difference between a peer
            // that has no mail and a peer that never ran an exchange at all,
            // and only one of them is worth the sysop's time.
            BbsForwardResult result = _forward.Result;

            string reason =
                $"no answer from {_forward.Peer} for {_stallTimeout.TotalSeconds:0} second(s) " +
                $"after the call connected, so no FBB exchange ran. The far end answered as a " +
                $"user board rather than as a forwarding partner: add {_forward.Peer} to that " +
                $"node's forwarding peers, or check that it is up.";

            _log?.Invoke($"Forwarding to {_forward.Peer} stopped: {reason}");

            _done.TrySetResult(result with
            {
                Graceful = false,
                Failure = reason,
            });

            return;
        }

        if (_repeatedChunks > 0)
        {
            _log?.Invoke(
                $"Forwarding with {_forward.Peer}: ignored {_repeatedChunks} block(s) that " +
                "arrived twice, once live and once from the session's replay buffer.");
        }

        _done.TrySetResult(_forward.Result);
    }

    private async Task SendAllAsync(IReadOnlyList<byte[]> chunks, CancellationToken cancellationToken)
    {
        foreach (var chunk in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 0xF0, the no-layer-3 PID: FBB text is a plain AX.25 payload. A
            // NET/ROM PID (0xCF) sends it to the NET/ROM decoder instead, which
            // drops it as a malformed datagram, so nothing is ever exchanged
            // and both ends simply wait.
            var ok = _sessions.SendLayer3(_portNum, _ax25, chunk.AsMemory(), Ax25Pid.NoLayer3);
            if (!ok)
            {
                _log?.Invoke($"Failed to send FBB data to {_forward.Peer}.");
                return;
            }
        }

        _lastActivity = DateTimeOffset.UtcNow;
    }
}
