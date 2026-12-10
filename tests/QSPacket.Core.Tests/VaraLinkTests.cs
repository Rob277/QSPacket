using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The VARA channel against a stub TNC: two sockets, CR-terminated command
/// lines, and a raw byte stream. What is checked is the host side of the
/// protocol and the length-prefixed AX.25 framing. The modem's own ARQ needs a
/// radio, and is not something a test can honestly claim.
/// </summary>
public sealed class VaraLinkTests : IAsyncLifetime
{
    private const string Node = "GB7TST-7";
    private const string Peer = "N0CALL";

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task OpeningSendsTheCallsignAndListens()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();

        Assert.True(channel.IsOpen);
        Assert.Equal("MYCALL " + Node, await stub.NextCommandAsync());
        Assert.Equal("LISTEN ON", await stub.NextCommandAsync());
    }

    [Fact]
    public async Task AnInboundSessionRaisesTheFramesItCarries()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        await stub.SendLineAsync($"CONNECTED {Peer} {Node} 2300");
        await WaitForAsync(() => channel.IsInSession);

        byte[] frame = Frame("W1ABC-1", Node, control: 0x3F, payload: "hello");

        await stub.SendDataAsync(Framed(frame));

        byte[] received = await NextFrameAsync(channel);

        Assert.Equal(frame, received);
        Assert.Equal(Peer, channel.Remote);
    }

    [Fact]
    public async Task TwoFramesInOneWriteAreDeliveredSeparately()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        await stub.SendLineAsync($"CONNECTED {Peer} {Node} 2300");
        await WaitForAsync(() => channel.IsInSession);

        byte[] first = Frame("W1ABC-1", Node, 0x3F, "one");
        byte[] second = Frame("W1ABC-2", Node, 0x3F, "two");

        byte[] batch = [.. Framed(first), .. Framed(second)];
        await stub.SendDataAsync(batch);

        Assert.Equal(first, await NextFrameAsync(channel));
        Assert.Equal(second, await NextFrameAsync(channel));
    }

    [Fact]
    public async Task TheFirstFrameForAStationDialsItAndIsSent()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        byte[] frame = Frame(Peer, Node, 0x3F, "connect request");

        Task send = channel.SendAsync(frame);

        Assert.Equal($"CONNECT {Node} {Peer}", await stub.NextCommandAsync());

        await stub.SendLineAsync($"CONNECTED {Peer} {Node} 2300");

        byte[] wire = await stub.ReadDataAsync(frame.Length + 2);
        Assert.Equal(Framed(frame), wire);

        await send.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(channel.IsInSession);
    }

    [Fact]
    public async Task AFailedDialIsReportedWithTheReason()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        Task send = channel.SendAsync(Frame(Peer, Node, 0x3F, "hello"));

        Assert.Equal($"CONNECT {Node} {Peer}", await stub.NextCommandAsync());
        await stub.SendLineAsync("WRONG");

        var error = await Assert.ThrowsAsync<IOException>(
            () => send.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Contains(Peer, error.Message);
    }

    [Fact]
    public async Task ADisconnectEndsTheSession()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        await stub.SendLineAsync($"CONNECTED {Peer} {Node} 2300");
        await WaitForAsync(() => channel.IsInSession);

        await stub.SendLineAsync("DISCONNECTED");

        await WaitForAsync(() => !channel.IsInSession);
        Assert.Null(channel.Remote);
    }

    [Fact]
    public async Task AFrameForAnotherStationIsRefusedDuringASession()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        await stub.SendLineAsync($"CONNECTED {Peer} {Node} 2300");
        await WaitForAsync(() => channel.IsInSession);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => channel.SendAsync(Frame("W9XYZ", Node, 0x3F, "wrong way")));

        Assert.Contains(Peer, error.Message);
    }

    [Fact]
    public async Task LosingTheModemIsReported()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        var faults = new ConcurrentQueue<string>();
        channel.Faulted += (_, e) => faults.Enqueue(e.Reason);

        await stub.DropAsync();

        await WaitForAsync(() => !faults.IsEmpty, 5000);
        Assert.Contains("control connection", faults.First());
    }

    [Fact]
    public async Task AFaultyLengthIsReportedRatherThanDelivered()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        await stub.SendLineAsync($"CONNECTED {Peer} {Node} 2300");
        await WaitForAsync(() => channel.IsInSession);

        var errors = new ConcurrentQueue<string>();
        channel.FrameError += (_, e) => errors.Enqueue(e.Reason);

        await stub.SendDataAsync([0xFF, 0xFF]);

        await WaitForAsync(() => !errors.IsEmpty, 5000);
        Assert.Contains("not an AX.25 frame", errors.First());
    }

    // -------------------------------------------------------------------- state

    [Fact]
    public async Task AFreshChannelIsDownAndSaysWhereTheModemShouldBe()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);

        Assert.Equal(VaraChannelStatus.Down, channel.Status);
        Assert.Contains("Down", channel.StatusText);
        Assert.Null(channel.LastFault);
    }

    [Fact]
    public async Task AnOpenChannelIsListeningAndSaysThePort()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        Assert.Equal(VaraChannelStatus.Listening, channel.Status);
        Assert.Contains(stub.ControlPort.ToString(), channel.StatusText);
    }

    [Fact]
    public async Task ASessionIsBusyWithThePeerAndADisconnectReturnsToListening()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        int changes = 0;
        channel.StateChanged += (_, _) => Interlocked.Increment(ref changes);

        await stub.SendLineAsync($"CONNECTED {Peer} {Node} 2300");
        await WaitForAsync(() => channel.Status == VaraChannelStatus.Busy);

        Assert.Contains(Peer, channel.StatusText);

        await stub.SendLineAsync("DISCONNECTED");
        await WaitForAsync(() => channel.Status == VaraChannelStatus.Listening);

        Assert.True(changes >= 2, $"StateChanged was raised {changes} time(s).");
    }

    [Fact]
    public async Task ALostModemIsFaultedWithTheReasonKept()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        await stub.DropAsync();

        await WaitForAsync(() => channel.Status == VaraChannelStatus.Faulted, 5000);

        Assert.NotNull(channel.LastFault);
        Assert.Contains("control connection", channel.LastFault!);
        Assert.Contains("Faulted", channel.StatusText);
    }

    [Fact]
    public async Task AClosedChannelIsDownAgain()
    {
        await using var stub = new StubVara();
        stub.Start();

        await using var channel = CreateChannel(stub);
        await channel.OpenAsync();
        await stub.ExpectInitialisationAsync();

        await channel.CloseAsync();

        Assert.Equal(VaraChannelStatus.Down, channel.Status);
    }

    // ------------------------------------------------------------------ helpers

    private static VaraTunnelTransport CreateChannel(StubVara stub) =>
        new("127.0.0.1", stub.ControlPort, stub.DataPort, "MERCURY", Node,
            idleTimeout: TimeSpan.FromMinutes(5));

    /// <summary>One AX.25 frame in host form: addresses, control, PID, payload.</summary>
    private static byte[] Frame(string destination, string source, byte control, string payload)
    {
        var frame = new List<byte>();
        frame.AddRange(Address(destination, last: false));
        frame.AddRange(Address(source, last: true));
        frame.Add(control);
        frame.Add(0xF0);
        frame.AddRange(Encoding.ASCII.GetBytes(payload));
        return [.. frame];
    }

    private static byte[] Address(string call, bool last)
    {
        string[] parts = call.Split('-');
        string baseCall = parts[0].PadRight(6);
        int ssid = parts.Length > 1 ? int.Parse(parts[1]) : 0;

        var bytes = new byte[7];
        for (int i = 0; i < 6; i++) bytes[i] = (byte)(char.ToUpperInvariant(baseCall[i]) << 1);
        bytes[6] = (byte)(0x60 | (ssid << 1) | (last ? 1 : 0));
        return bytes;
    }

    private static byte[] Framed(byte[] frame)
    {
        var wire = new byte[frame.Length + 2];
        wire[0] = (byte)(frame.Length >> 8);
        wire[1] = (byte)frame.Length;
        frame.CopyTo(wire, 2);
        return wire;
    }

    private static async Task<byte[]> NextFrameAsync(VaraTunnelTransport channel)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await using var frames = channel.ReceiveAsync(timeout.Token).GetAsyncEnumerator();

        Assert.True(await frames.MoveNextAsync(), "No frame arrived over the VARA channel.");
        return frames.Current;
    }

    private static async Task WaitForAsync(Func<bool> condition, int milliseconds = 3000)
    {
        DateTime until = DateTime.UtcNow.AddMilliseconds(milliseconds);

        while (DateTime.UtcNow < until)
        {
            if (condition()) return;
            await Task.Delay(20);
        }

        Assert.True(condition(), "The condition did not become true in time.");
    }

    /// <summary>
    /// A minimal VARA modem: it accepts the control and data sockets, records
    /// command lines and exchanges raw session bytes.
    /// </summary>
    private sealed class StubVara : IAsyncDisposable
    {
        private readonly TcpListener _control = new(IPAddress.Loopback, 0);
        private readonly TcpListener _data = new(IPAddress.Loopback, 0);
        private readonly Channel<string> _commands = Channel.CreateUnbounded<string>();
        private readonly Channel<byte> _session = Channel.CreateUnbounded<byte>();
        private readonly CancellationTokenSource _cts = new();

        private TcpClient? _controlClient;
        private TcpClient? _dataClient;

        public int ControlPort => ((IPEndPoint)_control.LocalEndpoint).Port;
        public int DataPort => ((IPEndPoint)_data.LocalEndpoint).Port;

        public void Start()
        {
            _control.Start();
            _data.Start();

            _ = AcceptAsync(_control, client =>
            {
                _controlClient = client;
                _ = ReadCommandsAsync(client);
            });

            _ = AcceptAsync(_data, client =>
            {
                _dataClient = client;
                _ = ReadSessionAsync(client);
            });
        }

        private async Task AcceptAsync(TcpListener listener, Action<TcpClient> take)
        {
            try
            {
                TcpClient client = await listener.AcceptTcpClientAsync(_cts.Token);
                take(client);
            }
            catch (Exception)
            {
                // Closing the stub.
            }
        }

        private async Task ReadCommandsAsync(TcpClient client)
        {
            NetworkStream stream = client.GetStream();
            var buffer = new byte[512];
            var line = new StringBuilder();

            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    int read = await stream.ReadAsync(buffer, _cts.Token);
                    if (read <= 0) break;

                    for (int i = 0; i < read; i++)
                    {
                        char c = (char)buffer[i];

                        if (c is '\r' or '\n')
                        {
                            if (line.Length > 0)
                            {
                                _commands.Writer.TryWrite(line.ToString());
                                line.Clear();
                            }

                            continue;
                        }

                        line.Append(c);
                    }
                }
            }
            catch (Exception)
            {
                // Closing the stub.
            }
        }

        private async Task ReadSessionAsync(TcpClient client)
        {
            NetworkStream stream = client.GetStream();
            var buffer = new byte[4096];

            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    int read = await stream.ReadAsync(buffer, _cts.Token);
                    if (read <= 0) break;

                    for (int i = 0; i < read; i++) _session.Writer.TryWrite(buffer[i]);
                }
            }
            catch (Exception)
            {
                // Closing the stub.
            }
        }

        public async Task ExpectInitialisationAsync()
        {
            Assert.Equal("MYCALL " + Node, await NextCommandAsync());
            Assert.Equal("LISTEN ON", await NextCommandAsync());
        }

        public async Task<string> NextCommandAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return await _commands.Reader.ReadAsync(timeout.Token);
        }

        public async Task SendLineAsync(string line)
        {
            TcpClient client = _controlClient
                ?? throw new InvalidOperationException("The control socket is not connected.");

            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(line + "\r"), _cts.Token);
        }

        public async Task SendDataAsync(byte[] bytes)
        {
            TcpClient client = _dataClient
                ?? throw new InvalidOperationException("The data socket is not connected.");

            await client.GetStream().WriteAsync(bytes, _cts.Token);
        }

        public async Task<byte[]> ReadDataAsync(int count)
        {
            var result = new byte[count];

            for (int i = 0; i < count; i++)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                result[i] = await _session.Reader.ReadAsync(timeout.Token);
            }

            return result;
        }

        public Task DropAsync()
        {
            _controlClient?.Dispose();
            _dataClient?.Dispose();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _control.Stop();
            _data.Stop();
            _controlClient?.Dispose();
            _dataClient?.Dispose();
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
