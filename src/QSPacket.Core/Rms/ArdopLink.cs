using System.Text;

namespace QSPacket.Core.Rms;

/// <summary>
/// One live ARDOP ARQ session that this station placed, as a byte stream.
/// <para>
/// The modem still owns the link: this wrapper only writes session bytes,
/// reads what arrived, and closes with a disconnect request. When the modem
/// reports <c>DISCONNECTED</c> - or the gateway stops - reads return 0 and
/// <see cref="Disconnected"/> completes, so a caller loop ends without waiting
/// for a timeout that will never come.
/// </para>
/// </summary>
public sealed class ArdopLink : IAsyncDisposable
{
    private readonly ArdopTnc _tnc;
    private readonly TaskCompletionSource _ended;
    private readonly CancellationToken _gatewayToken;
    private readonly TimeSpan _idleTimeout;
    private readonly Action<string>? _log;
    private readonly CancellationTokenSource _abort = new();
    private readonly Task _onEnded;

    private int _closed;
    private bool _disposed;

    internal ArdopLink(
        ArdopTnc tnc,
        string remote,
        TaskCompletionSource ended,
        CancellationToken gatewayToken,
        TimeSpan idleTimeout,
        Action<string>? log)
    {
        _tnc = tnc;
        Remote = remote;
        _ended = ended;
        _gatewayToken = gatewayToken;
        _idleTimeout = idleTimeout;
        _log = log;

        // The modem can end the session while a read is pending. Cancelling
        // that read is what makes the end immediate; leaving it pending would
        // also let it eat the first bytes of the next session.
        _onEnded = ended.Task.ContinueWith(
            _ =>
            {
                try { _abort.Cancel(); } catch (ObjectDisposedException) { /* disposing */ }
            },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>The station called, as the modem confirmed it.</summary>
    public string Remote { get; }

    /// <summary>Completes when the modem ends the session.</summary>
    public Task Disconnected => _ended.Task;

    public bool IsClosed => _ended.Task.IsCompleted;

    /// <summary>Queues session bytes for transmission. ARDOP sends them as it can.</summary>
    public async Task WriteAsync(
        ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        if (data.Length == 0) return;
        await _tnc.WriteDataAsync(data, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads what the far station has sent. Returns 0 when the session has
    /// ended, the modem closed, or nothing arrived for the idle timeout.
    /// </summary>
    public async Task<int> ReadAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, _gatewayToken, _abort.Token);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
        idle.CancelAfter(_idleTimeout);

        try
        {
            return await _tnc.ReadDataAsync(buffer, idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!_gatewayToken.IsCancellationRequested && !_abort.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                _log?.Invoke(
                    $"ARDOP: {Remote} was silent for {_idleTimeout.TotalSeconds:0}s; ending the call.");
            }

            return 0;
        }
        catch (ObjectDisposedException)
        {
            return 0;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Ends the session politely: ask the modem to disconnect, then wait
    /// briefly for it to confirm. A modem that has already gone is not an error.
    /// </summary>
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;

        // The modem already ended this session; a DISCONNECT now would be a
        // command for a call that no longer exists. Disposal reaches here too,
        // which is how a dropped session used to leave one behind.
        if (_ended.Task.IsCompleted) return;

        try
        {
            await _tnc.SendCommandAsync("DISCONNECT", cancellationToken).ConfigureAwait(false);
            await _ended.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _log?.Invoke($"ARDOP: the modem did not confirm the disconnect from {Remote}.");
        }
        catch (OperationCanceledException)
        {
            // Closing anyway.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The modem went away; the session is over either way.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await CloseAsync().ConfigureAwait(false);

        // Let the continuation finish touching _abort before it is disposed.
        try { await _onEnded.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
        catch (Exception) { /* already ended */ }

        _abort.Dispose();
    }

    /// <summary>Used by tests and callers that only need the wire form of chunks.</summary>
    public static byte[] Concat(IReadOnlyList<byte[]> chunks)
    {
        int total = chunks.Sum(chunk => chunk.Length);
        var batch = new byte[total];
        int offset = 0;

        foreach (byte[] chunk in chunks)
        {
            chunk.CopyTo(batch, offset);
            offset += chunk.Length;
        }

        return batch;
    }

    /// <summary>ASCII view of chunks, for logging and tests. Never for wire data.</summary>
    public static string Describe(IReadOnlyList<byte[]> chunks) =>
        Encoding.ASCII.GetString(Concat(chunks));
}
