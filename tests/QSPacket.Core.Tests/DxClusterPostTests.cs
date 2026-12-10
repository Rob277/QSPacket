using System.Net;
using System.Net.Sockets;
using System.Text;
using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Posting a spot. A DX cluster has no submission API: the spot is a line on
/// the same connection the feed arrives on, so the test runs a fake cluster on
/// loopback and reads exactly what was written.
/// </summary>
public sealed class DxClusterPostTests
{
    [Fact]
    public async Task APostedSpot_GoesDownTheLiveConnection()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var received = new List<string>();
        var secondLine = new TaskCompletionSource();

        _ = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            using var writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true };

            await writer.WriteLineAsync("Welcome to the test cluster");

            while (true)
            {
                string? line = await reader.ReadLineAsync();
                if (line is null) break;

                lock (received)
                {
                    received.Add(line);
                    if (received.Count >= 2) secondLine.TrySetResult();
                }
            }
        });

        await using var dx = new DxClusterService("127.0.0.1", port, "GB7TST");

        dx.Start();
        // A loaded runner can take seconds to accept the loopback connection.
        // Wait for the feed's own state and fail with that state if it never
        // comes up, rather than posting into a dead socket and calling the
        // refusal a result.
        await TestWait.UntilAsync(
            () => dx.IsConnected,
            "the DX cluster feed to report connected",
            TimeSpan.FromSeconds(30),
            () => "status: " + dx.Status + "\nlast error: " + (dx.LastError ?? "none"));

        string result = await dx.SendSpotAsync("K1ABC", 14025, "Strong into New England");

        Assert.Equal("Posted K1ABC on 14025.0 kHz.", result);

        await secondLine.Task.WaitAsync(TimeSpan.FromSeconds(5));

        lock (received)
        {
            Assert.Equal("GB7TST", received[0]);
            Assert.Equal("DX 14025.0 K1ABC Strong into New England", received[1]);
        }

        listener.Stop();
    }

    [Fact]
    public async Task AnImpossibleFrequency_IsRefusedWithAReason()
    {
        await using var dx = new DxClusterService("127.0.0.1", 1, "GB7TST");

        string result = await dx.SendSpotAsync("K1ABC", 0, "Nowhere");

        Assert.Contains("is not a frequency", result);
    }

    [Fact]
    public async Task AnImpossibleCallsign_IsRefusedWithAReason()
    {
        await using var dx = new DxClusterService("127.0.0.1", 1, "GB7TST");

        string result = await dx.SendSpotAsync("K1 ABC", 14025, "Spaced out");

        Assert.Contains("is not a callsign", result);
    }

    [Fact]
    public async Task APostWithNoComment_IsRefused()
    {
        await using var dx = new DxClusterService("127.0.0.1", 1, "GB7TST");

        string result = await dx.SendSpotAsync("K1ABC", 14025, "   ");

        Assert.Contains("needs a comment", result);
    }

    /// <summary>Nothing may be claimed as posted when no feed is up.</summary>
    [Fact]
    public async Task APostWhileOffline_SaysNothingWasSent()
    {
        await using var dx = new DxClusterService("127.0.0.1", 1, "GB7TST");

        string result = await dx.SendSpotAsync("K1ABC", 14025, "Offline test");

        Assert.Contains("not connected", result);
        Assert.DoesNotContain("Posted", result);
    }
}
