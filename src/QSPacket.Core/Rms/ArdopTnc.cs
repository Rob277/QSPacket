using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace QSPacket.Core.Rms;

/// <summary>
/// The host side of an ARDOP modem's TCP interface — the one ardopcf speaks.
/// <para>
/// ARDOP gives a host two sockets: a command socket carrying CR-terminated
/// ASCII lines in both directions, and a data socket carrying the bytes of the
/// current ARQ session. The modem owns the radio, the ARQ state machine and
/// every retransmission; this class only moves lines and bytes.
/// </para>
/// <para>
/// Nothing here decides policy. Which callsign to answer on, whether to listen,
/// and what a connect request means all belong to <see cref="ArdopGateway"/>.
/// </para>
/// </summary>
public sealed class ArdopTnc : IAsyncDisposable
{
    /// <summary>Longest command line accepted; ardopcf's are far shorter.</summary>
    private const int MaximumLineBytes = 1024;

    private readonly string _host;
    private readonly int _commandPort;
    private readonly int _dataPort;
    private readonly TimeSpan _connectTimeout;

    private TcpClient? _commandClient;
    private TcpClient? _dataClient;
    private NetworkStream? _commandStream;
    private NetworkStream? _dataStream;

    // Command writes come from the session (DISCONNECT) and from the gateway
    // (initialisation), so they are serialised: two lines interleaved on one
    // socket would be one malformed command.
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private bool _disposed;

    // The data socket is framed, not a byte stream: ardopcf prefixes each
    // block with a 2-byte big-endian length, and tags blocks coming back
    // (ARQ/FEC/ERR/IDF). Payload left over from a frame is held here until
    // the caller's next read.
    private readonly List<byte> _pendingData = new();
    private readonly byte[] _lengthHeader = new byte[2];

    /// <param name="host">Where the modem listens. Usually loopback.</param>
    /// <param name="commandPort">The command socket, 8515 by default.</param>
    /// <param name="dataPort">The data socket, 8516 by default.</param>
    public ArdopTnc(
        string host, int commandPort, int dataPort, TimeSpan? connectTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("An ARDOP modem host must be provided.", nameof(host));

        if (commandPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(commandPort), commandPort, "Port must be 1-65535.");

        if (dataPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(dataPort), dataPort, "Port must be 1-65535.");

        _host = host.Trim();
        _commandPort = commandPort;
        _dataPort = dataPort;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
    }

    public string Description => $"ARDOP modem {_host}:{_commandPort}/{_dataPort}";

    public bool IsOpen => _commandStream is not null && _dataStream is not null;

    /// <summary>Session bytes handed to the modem since the link opened.</summary>
    public long BytesWritten { get; private set; }

    /// <summary>Session bytes the modem has delivered since the link opened.</summary>
    public long BytesRead { get; private set; }

    /// <summary>Connects both sockets. Either both come up or neither does.</summary>
    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (IsOpen) return;

        _commandClient = await ConnectAsync(_commandPort, "command", cancellationToken)
            .ConfigureAwait(false);

        try
        {
            _dataClient = await ConnectAsync(_dataPort, "data", cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            _commandClient.Dispose();
            _commandClient = null;
            throw;
        }

        _commandStream = _commandClient.GetStream();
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
                $"Timed out connecting to the ARDOP modem's {which} port at {_host}:{port} " +
                $"after {_connectTimeout.TotalSeconds:0}s. Is ardopcf running?");
        }
        catch (SocketException ex)
        {
            client.Dispose();
            throw new IOException(
                $"Could not connect to the ARDOP modem's {which} port at {_host}:{port}: " +
                $"{ex.Message}. Start ardopcf and check its TCP ports.",
                ex);
        }
    }

    /// <summary>Sends one command line. The CR ardopcf requires is added here.</summary>
    public async Task SendCommandAsync(string command, CancellationToken cancellationToken = default)
    {
        var stream = _commandStream
            ?? throw new InvalidOperationException("The ARDOP modem is not connected.");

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
    /// Reads command lines as ardopcf sends them, ending when the socket closes.
    /// Unknown lines are yielded as-is: the caller decides what they mean.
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

                if (c == '\r')
                {
                    if (line.Length > 0)
                    {
                        string complete = line.ToString();
                        line.Clear();
                        yield return complete;
                    }

                    continue;
                }

                if (c == '\n' || line.Length >= MaximumLineBytes) continue;
                line.Append(c);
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
        if (_commandStream is null) return -1;

        try
        {
            return await _commandStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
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
            // The modem went away; the caller's loop ends and the gateway
            // reports the closure.
            return -1;
        }
    }

    /// <summary>Largest payload one length prefix can describe.</summary>
    private const int MaximumDataBlock = 65535;

    /// <summary>
    /// Queues bytes for transmission in the current ARQ session. ardopcf sends
    /// them as the protocol allows; this does not wait for them to go on air.
    /// The data socket takes each block length-prefixed.
    /// </summary>
    public async Task WriteDataAsync(
        ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var stream = _dataStream
            ?? throw new InvalidOperationException("The ARDOP modem is not connected.");

        if (data.Length == 0) return;

        for (int offset = 0; offset < data.Length; offset += MaximumDataBlock)
        {
            int count = Math.Min(MaximumDataBlock, data.Length - offset);

            byte[] header = [(byte)(count >> 8), (byte)count];
            await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(data.Slice(offset, count), cancellationToken)
                .ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        BytesWritten += data.Length;
    }

    /// <summary>
    /// Reads what the modem has received for this session. Only ARQ payload is
    /// returned: FEC, ERR and ID frames belong to modes a session never uses,
    /// and ardopcf guarantees they are not mixed into an ARQ stream.
    /// </summary>
    public async Task<int> ReadDataAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var stream = _dataStream
            ?? throw new InvalidOperationException("The ARDOP modem is not connected.");

        while (_pendingData.Count == 0)
        {
            await ReadExactlyAsync(stream, _lengthHeader, cancellationToken)
                .ConfigureAwait(false);

            int length = (_lengthHeader[0] << 8) | _lengthHeader[1];

            if (length < 3)
                throw new IOException(
                    $"The ARDOP modem sent a {length}-byte data block, too short for its tag.");

            byte[] frame = new byte[length];
            await ReadExactlyAsync(stream, frame, cancellationToken).ConfigureAwait(false);

            string tag = Encoding.ASCII.GetString(frame, 0, 3);
            if (tag != "ARQ") continue;

            for (int i = 3; i < frame.Length; i++) _pendingData.Add(frame[i]);
        }

        int take = Math.Min(buffer.Length, _pendingData.Count);
        for (int i = 0; i < take; i++) buffer.Span[i] = _pendingData[i];
        _pendingData.RemoveRange(0, take);

        BytesRead += take;
        return take;
    }

    private static async Task ReadExactlyAsync(
        NetworkStream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int offset = 0;

        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[offset..], cancellationToken)
                .ConfigureAwait(false);

            if (read == 0)
                throw new IOException("The ARDOP modem closed the data socket.");

            offset += read;
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;

        try { _commandStream?.Dispose(); } catch (Exception) { /* closing */ }
        try { _dataStream?.Dispose(); } catch (Exception) { /* closing */ }
        _commandClient?.Dispose();
        _dataClient?.Dispose();

        _commandStream = null;
        _dataStream = null;
        _commandClient = null;
        _dataClient = null;

        _commandGate.Dispose();
        return ValueTask.CompletedTask;
    }
}
