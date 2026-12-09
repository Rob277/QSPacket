using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace QSPacket.Core.Tests;

/// <summary>
/// ardopcf's host interface, minimised for tests: accept a command and a
/// data socket, record the CR-terminated commands, and let the test read
/// them back. Shared by every test that starts the HF gateway, so it sits
/// outside any one test class.
/// </summary>
internal sealed class FakeLoopbackModem : IAsyncDisposable
{
    private readonly TcpListener _commandListener = new(IPAddress.Loopback, 0);
    private readonly TcpListener _dataListener = new(IPAddress.Loopback, 0);
    private readonly Channel<string> _commands = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();

    private TcpClient? _commandClient;
    private TcpClient? _dataClient;
    private Task? _accept;

    public int CommandPort => ((IPEndPoint)_commandListener.LocalEndpoint).Port;

    public int DataPort => ((IPEndPoint)_dataListener.LocalEndpoint).Port;

    public void Start()
    {
        _commandListener.Start();
        _dataListener.Start();
        _accept = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient command;
            TcpClient data;

            try
            {
                command = await _commandListener.AcceptTcpClientAsync(_cts.Token);
                data = await _dataListener.AcceptTcpClientAsync(_cts.Token);
            }
            catch (Exception) when (_cts.IsCancellationRequested)
            {
                return;
            }

            lock (_gate)
            {
                _commandClient = command;
                _dataClient = data;
            }

            await ReadCommandsAsync(command).ConfigureAwait(false);

            lock (_gate)
            {
                _commandClient?.Dispose();
                _dataClient?.Dispose();
                _commandClient = null;
                _dataClient = null;
            }
        }
    }

    private async Task ReadCommandsAsync(TcpClient client)
    {
        var buffer = new byte[256];
        var line = new StringBuilder();

        try
        {
            NetworkStream stream = client.GetStream();

            while (!_cts.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, _cts.Token);
                if (read == 0) return;

                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] == (byte)'\r')
                    {
                        if (line.Length > 0) await _commands.Writer.WriteAsync(line.ToString());
                        line.Clear();
                    }
                    else if (buffer[i] != (byte)'\n')
                    {
                        line.Append((char)buffer[i]);
                    }
                }
            }
        }
        catch (Exception) when (_cts.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception)
        {
            // This connection was dropped; the accept loop takes the next.
        }
    }

    public async Task<string> NextCommandAsync()
    {
        return await _commands.Reader.ReadAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(10));
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();

        lock (_gate)
        {
            _commandClient?.Dispose();
            _dataClient?.Dispose();
        }

        _commandListener.Stop();
        _dataListener.Stop();

        if (_accept is not null)
        {
            try { await _accept.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception) { /* shutting down */ }
        }

        _cts.Dispose();
    }
}
