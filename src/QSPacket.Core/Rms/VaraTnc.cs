using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace QSPacket.Core.Rms;

/// <summary>
/// The host side of a VARA-compatible TNC, as Mercury and Data2G both speak it.
/// <para>
/// VARA gives a program two sockets: a control socket carrying CR-terminated
/// ASCII lines in both directions, and a data socket carrying the bytes of the
/// one ARQ session the modem serves. The modem owns the waveform, the ARQ
/// state machine and every retransmission; this class only moves lines and
/// bytes. Which callsign to use and what a connect means belong to the caller.
/// </para>
/// </summary>
public sealed class VaraTnc : IAsyncDisposable
{
    /// <summary>Longest command line accepted; VARA's are far shorter.</summary>
    private const int MaximumLineBytes = 1024;

    private readonly string _host;
    private readonly int _controlPort;
    private readonly int _dataPort;
    private readonly TimeSpan _connectTimeout;

    private TcpClient? _controlClient;
    private TcpClient? _dataClient;
    private NetworkStream? _controlStream;
    private NetworkStream? _dataStream;

    // Command writes come from the transport (MYCALL, CONNECT) and the session
    // end (DISCONNECT), so they are serialised: two lines interleaved on one
    // socket would be one malformed command.
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private bool _disposed;

    /// <param name="host">Where the modem listens. Usually loopback.</param>
    /// <param name="controlPort">The VARA command port, 8300 by default.</param>
    /// <param name="dataPort">The VARA data port, control port + 1.</param>
    public VaraTnc(
        string host, int controlPort, int dataPort, TimeSpan? connectTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("A VARA modem host must be provided.", nameof(host));

        if (controlPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(controlPort), controlPort, "Port must be 1-65535.");

        if (dataPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(dataPort), dataPort, "Port must be 1-65535.");

        _host = host.Trim();
        _controlPort = controlPort;
        _dataPort = dataPort;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
    }

    public string Description => $"VARA TNC {_host}:{_controlPort}/{_dataPort}";

    public bool IsOpen => _controlStream is not null && _dataStream is not null;

    /// <summary>Session bytes handed to the modem since the link opened.</summary>
    public long BytesWritten { get; private set; }

    /// <summary>Session bytes the modem delivered since the link opened.</summary>
    public long BytesRead { get; private set; }

    /// <summary>Connects both sockets. Either both come up or neither does.</summary>
    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (IsOpen) return;

        _controlClient = await ConnectAsync(_controlPort, "control", cancellationToken)
            .ConfigureAwait(false);

        try
        {
            _dataClient = await ConnectAsync(_dataPort, "data", cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            _controlClient.Dispose();
            _controlClient = null;
            throw;
        }

        _controlStream = _controlClient.GetStream();
        _dataStream = _dataClient.GetStream();
    }

    private async Task<TcpClient> ConnectAsync(
        int port, string which, CancellationToken cancellationToken)
    {
        var client = new TcpClient();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_connectTimeout);

        try
        {
            await client.ConnectAsync(_host, port, timeout.Token).ConfigureAwait(false);
            return client;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw new IOException(
                $"Timed out connecting to the VARA modem's {which} port at {_host}:{port} " +
                $"after {_connectTimeout.TotalSeconds:0}s. Is Mercury or Data2G running?");
        }
        catch (SocketException ex)
        {
            client.Dispose();
            throw new IOException(
                $"Could not connect to the VARA modem's {which} port at {_host}:{port}: " +
                $"{ex.Message}. Start Mercury or Data2G and check its TCP ports.",
                ex);
        }
    }

    /// <summary>Sends one command line. The CR VARA requires is added here.</summary>
    public async Task SendCommandAsync(string command, CancellationToken cancellationToken = default)
    {
        var stream = _controlStream
            ?? throw new InvalidOperationException("The VARA modem is not connected.");

        byte[] bytes = Encoding.ASCII.GetBytes(command + "\r");

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    /// <summary>
    /// Reads control lines as the modem sends them, ending when the socket
    /// closes. Unknown lines are yielded as-is: the caller decides what they mean.
    /// </summary>
    public async IAsyncEnumerable<string> ReadCommandsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var buffer = new byte[512];
        var line = new StringBuilder();

        while (!cancellationToken.IsCancellationRequested)
        {
            int read = await ReadCommandBytesAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0) yield break;

            for (int i = 0; i < read; i++)
            {
                char c = (char)buffer[i];

                if (c == '\r' || c == '\n')
                {
                    if (line.Length > 0)
                    {
                        string complete = line.ToString();
                        line.Clear();
                        yield return complete;
                    }

                    continue;
                }

                if (line.Length < MaximumLineBytes) line.Append(c);
            }
        }
    }

    /// <summary>
    /// One socket read, with end-of-stream and closure reported as -1 rather
    /// than thrown. Kept out of the iterator because C# cannot yield from a
    /// try block that catches.
    /// </summary>
    private async Task<int> ReadCommandBytesAsync(
        byte[] buffer, CancellationToken cancellationToken)
    {
        if (_controlStream is null) return -1;

        try
        {
            return await _controlStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return -1;
        }
        catch (ObjectDisposedException)
        {
            return -1;
        }
        catch (IOException)
        {
            return -1;
        }
    }

    /// <summary>
    /// Queues session bytes for transmission. The modem segments them itself;
    /// there is no length prefix on the VARA data socket.
    /// </summary>
    public async Task WriteDataAsync(
        ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var stream = _dataStream
            ?? throw new InvalidOperationException("The VARA modem is not connected.");

        if (data.Length == 0) return;

        await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        BytesWritten += data.Length;
    }

    /// <summary>
    /// Reads bytes the far station sent. Returns 0 when the modem closed the
    /// data socket.
    /// </summary>
    public async Task<int> ReadDataAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var stream = _dataStream
            ?? throw new InvalidOperationException("The VARA modem is not connected.");

        try
        {
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            BytesRead += read;
            return read;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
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

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;

        try { _controlStream?.Dispose(); } catch (Exception) { /* closing */ }
        try { _dataStream?.Dispose(); } catch (Exception) { /* closing */ }
        _controlClient?.Dispose();
        _dataClient?.Dispose();

        _controlStream = null;
        _dataStream = null;
        _controlClient = null;
        _dataClient = null;

        _commandGate.Dispose();
        return ValueTask.CompletedTask;
    }
}
