using System.Net;
using System.Net.Sockets;
using System.Text;
using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A cluster is a text stream, so the parser is where the value is: banners and
/// operator chatter must not become spots, and a spot must lose the trailing
/// UTC stamp the cluster appends. The feed test runs over a real socket, which
/// is the only way to know the login line and the reader actually work.
/// </summary>
public sealed class DxClusterServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 34, 0, TimeSpan.Zero);

    [Fact]
    public void ASpotLine_BecomesASpot()
    {
        var spot = DxClusterService.ParseLine(
            "DX de W3LPL:      14225.0  K1TTT        CW loud in MD                     1234Z", Now);

        Assert.NotNull(spot);
        Assert.Equal("W3LPL", spot!.Spotter);
        Assert.Equal(14225.0, spot.FrequencyKhz, 1);
        Assert.Equal("K1TTT", spot.DxCall);
        Assert.Equal("CW loud in MD", spot.Comment);
        Assert.Equal("20M", spot.Band);
        Assert.Contains("14225.0 K1TTT CW loud in MD", spot.Format());
    }

    [Theory]
    [InlineData("Welcome to the W3LPL cluster")]
    [InlineData("Hello GB7TST, 3 users online")]
    [InlineData("DX de W3LPL: not a frequency")]
    public void AnythingElse_IsNotASpot(string line) =>
        Assert.Null(DxClusterService.ParseLine(line, Now));

    [Theory]
    [InlineData(1825, "160M")]
    [InlineData(7025, "40M")]
    [InlineData(144300, "2M")]
    [InlineData(27000, "")]
    public void AFrequency_IsLabelledWithItsBand(double khz, string band) =>
        Assert.Equal(band, DxSpot.BandOf(khz));

    [Fact]
    public async Task TheFeed_LogsInWithTheNodeCallAndKeepsWhatItHears()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var service = new DxClusterService("127.0.0.1", port, "GB7TST-7", () => Now);

        try
        {
            service.Start();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var client = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = client.GetStream();

            var writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true };
            var reader = new StreamReader(stream, Encoding.ASCII);

            Assert.Equal("GB7TST-7", await reader.ReadLineAsync(timeout.Token));

            await writer.WriteLineAsync("Welcome to the test cluster");
            await writer.WriteLineAsync("DX de W3LPL:      14225.0  K1TTT        CW loud in MD      1234Z");
            await writer.WriteLineAsync("DX de G4ABC:       7005.0  DL1XYZ       SSB");

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (service.Recent().Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(20);

            var spots = service.Recent();

            // Newest first: the 40 m spot arrived last.
            Assert.Collection(spots,
                newest => Assert.Equal("DL1XYZ", newest.DxCall),
                older =>
                {
                    Assert.Equal("K1TTT", older.DxCall);
                    Assert.Equal("20M", older.Band);
                });

            // Filtering is by band or callsign, both of which operators ask.
            Assert.Single(service.Matching("20M"));
            Assert.Equal("DL1XYZ", Assert.Single(service.Matching("G4ABC")).DxCall);
            Assert.Equal(2, service.Matching("").Count);
        }
        finally
        {
            await service.DisposeAsync();
            listener.Stop();
        }
    }
}
