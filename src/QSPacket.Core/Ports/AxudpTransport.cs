using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Packet.Ax25;
using Packet.Axudp;
using Packet.Core;

namespace QSPacket.Core.Ports;

/// <summary>
/// AX.25 over UDP to one linked node: the AXIP/AXUDP tunnel LinBPQ's BPQAXIP,
/// XRouter, ax25ipd and JNOS speak.
/// <para>
/// The wire form is RFC 1226 style: the UDP payload is the bare AX.25 frame
/// body followed by the 2-octet FCS. That FCS is unconditional — there is no
/// FCS-less variant any real peer accepts — so <see cref="Packet.Axudp.AxudpMultipointSocket"/>
/// appends it on send and validates and strips it on receive.
/// </para>
/// <para>
/// <b>One peer per port.</b> A node links to a specific station by address, so
/// the configured <c>IPADDR</c> is the only sender whose datagrams are accepted.
/// A datagram from anything else is reported through
/// <see cref="IPortTransport.FrameError"/> and dropped rather than fed to the
/// AX.25 layer: an internet-exposed UDP port must not be an injection point.
/// The peer's source port is not checked, because a peer behind NAT will not
/// send from the port it listens on.
/// </para>
/// <para>
/// <b>What this cannot count.</b> The socket drops a datagram whose FCS does not
/// check before we ever see it, so a corrupt AXUDP frame never reaches the bad
/// frame counter. That is the library's behaviour, and it matches every real
/// peer (they drop bad-CRC datagrams silently too); it is stated here so the
/// counter is not read as a complete picture of link quality.
/// </para>
/// </summary>
public sealed class AxudpTransport : IPortTransport
{
    private readonly string _peerHost;
    private readonly int _peerPort;
    private readonly int _localPort;
    private readonly TimeSpan _resolveTimeout;

    private AxudpMultipointSocket? _socket;
    private IPAddress? _peerAddress;
    private IPEndPoint? _peerEndpoint;
    private bool _disposed;

    /// <param name="peerHost">The linked node's address (or a name that resolves to one).</param>
    /// <param name="peerPort">
    /// The UDP port the peer listens on. Both ends of an AXUDP link normally use
    /// the same port (10093 by convention).
    /// </param>
    /// <param name="localPort">
    /// The local UDP port to bind. Null binds <paramref name="peerPort"/>, which
    /// is what a two-node link wants: each end listens where the other dials.
    /// Tests and multi-peer hosts pass an explicit port.
    /// </param>
    /// <param name="resolveTimeout">How long to wait for a DNS lookup of <paramref name="peerHost"/>.</param>
    public AxudpTransport(
        string peerHost,
        int peerPort,
        int? localPort = null,
        TimeSpan? resolveTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(peerHost))
            throw new ArgumentException("A peer address must be provided.", nameof(peerHost));
        if (peerPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(peerPort), peerPort, "UDP port must be 1-65535.");

        int local = localPort ?? peerPort;
        if (local is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(localPort), local, "Local UDP port must be 1-65535.");

        _peerHost = peerHost.Trim();
        _peerPort = peerPort;
        _localPort = local;
        _resolveTimeout = resolveTimeout ?? TimeSpan.FromSeconds(10);
    }

    public string Description =>
        _localPort == _peerPort
            ? $"AXUDP {_peerHost}:{_peerPort}"
            : $"AXUDP {_peerHost}:{_peerPort} (local {_localPort})";

    public bool IsOpen => _socket is not null;

    /// <summary>
    /// True: the AXUDP socket validates the trailing FCS and hands up the bare
    /// frame body, which is already the host form the AX.25 parser expects.
    /// </summary>
    public bool ModemStripsFcs => true;

    public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() =>
        new Ax25TransportAdapter(this);

    public event EventHandler<FrameErrorEventArgs>? FrameError;
    public event EventHandler<TransportFaultedEventArgs>? Faulted;

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (_socket is not null) return;

        IPAddress address = await ResolvePeerAsync(cancellationToken);

        try
        {
            _socket = new AxudpMultipointSocket(_localPort);
        }
        catch (SocketException ex)
        {
            throw new IOException(
                $"Could not bind UDP port {_localPort} for AXUDP: {ex.Message}. " +
                "AXUDP uses one UDP socket per port, so another program (or another " +
                "AXIP node) is probably already using it. Stop that, or set a different UDPPORT.",
                ex);
        }

        _peerAddress = address;
        _peerEndpoint = new IPEndPoint(address, _peerPort);
    }

    /// <summary>
    /// Resolves the peer once, at open time, so a name that fails to resolve is a
    /// clear failure to open rather than a send-time surprise.
    /// </summary>
    private async Task<IPAddress> ResolvePeerAsync(CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(_peerHost, out var literal))
        {
            if (literal.AddressFamily != AddressFamily.InterNetwork)
                throw new IOException(
                    $"AXUDP peer '{_peerHost}' is not an IPv4 address. AXUDP carries " +
                    "AX.25 over IPv4 only; give the peer's IPv4 address.");
            return literal;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_resolveTimeout);

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(_peerHost, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException(
                $"Timed out resolving AXUDP peer '{_peerHost}' after " +
                $"{_resolveTimeout.TotalSeconds:F0}s.");
        }
        catch (SocketException ex)
        {
            throw new IOException($"Could not resolve AXUDP peer '{_peerHost}': {ex.Message}", ex);
        }

        foreach (var address in addresses)
        {
            if (address.AddressFamily == AddressFamily.InterNetwork)
                return address;
        }

        throw new IOException(
            $"AXUDP peer '{_peerHost}' has no IPv4 address. AXUDP carries AX.25 over IPv4 only.");
    }

    public Task CloseAsync()
    {
        _socket?.Dispose();
        _socket = null;
        _peerEndpoint = null;
        return Task.CompletedTask;
    }

    public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        var socket = _socket ?? throw new InvalidOperationException("Transport is not open.");
        var peer = _peerEndpoint ?? throw new InvalidOperationException("Transport is not open.");

        try
        {
            // Appends the 2-octet FCS; the caller passes host form.
            await socket.SendAsync(peer, frame, cancellationToken);
        }
        catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException)
        {
            RaiseFault($"Send to {peer} failed: {ex.Message}", ex);
            throw;
        }
    }

    public async IAsyncEnumerable<byte[]> ReceiveAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var socket = _socket ?? throw new InvalidOperationException("Transport is not open.");
        IPAddress? peerAddress = _peerAddress;

        while (!cancellationToken.IsCancellationRequested)
        {
            AxudpMultipointReceiveResult received;

            try
            {
                received = await socket.ReceiveAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }
            catch (ObjectDisposedException)
            {
                yield break; // closed while waiting
            }
            catch (Exception ex)
            {
                RaiseFault($"Receive failed: {ex.Message}", ex);
                yield break;
            }

            // Only the configured peer may feed the node. A source port is not
            // checked: a NATed peer sends from a different one.
            if (peerAddress is not null &&
                received.From.Address is { } sender &&
                !sender.Equals(peerAddress))
            {
                FrameError?.Invoke(this, new FrameErrorEventArgs
                {
                    Reason = $"AXUDP datagram from unmapped sender {received.From}; " +
                             $"this port is linked to {peerAddress} only",
                    Length = received.RawFrame.Length,
                    RawFrame = received.RawFrame,
                });
                continue;
            }

            if (!Ax25Frame.TryParse(received.RawFrame, Ax25ParseOptions.Lenient, out _))
            {
                FrameError?.Invoke(this, new FrameErrorEventArgs
                {
                    Reason = "AXUDP datagram was not a parseable AX.25 frame",
                    Length = received.RawFrame.Length,
                    RawFrame = received.RawFrame,
                });
                continue;
            }

            yield return received.RawFrame;
        }
    }

    private void RaiseFault(string reason, Exception? ex) =>
        Faulted?.Invoke(this, new TransportFaultedEventArgs
        {
            Reason = reason,
            Exception = ex,
            IsRetryable = true,
        });

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;

        _socket?.Dispose();
        _socket = null;
        _peerEndpoint = null;

        return ValueTask.CompletedTask;
    }
}
