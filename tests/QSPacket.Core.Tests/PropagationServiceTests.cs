using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// SWPC publishes five products the PROP page uses, in two different JSON
/// shapes: a header-row table for the three-hourly Kp, and objects for the
/// rest. Both are exercised here, because the 2026 format change is exactly
/// the kind of upstream change that would otherwise silence the node.
/// </summary>
public sealed class PropagationServiceTests
{
    private const string KpNow = """
        [
          { "time_tag": "2026-12-08T11:59:00", "kp_index": 1.67, "estimated": true },
          { "time_tag": "2026-12-08T12:59:00", "kp_index": 2.33, "estimated": true }
        ]
        """;

    private const string KpThreeHourly = """
        [
          ["time_tag", "Kp", "a_running", "station_count"],
          ["2026-12-08 03:00:00.000", "3.67", "15", "8"],
          ["2026-12-08 06:00:00.000", "4.33", "18", "8"],
          ["2026-12-08 09:00:00.000", "2.00", "10", "8"]
        ]
        """;

    private const string KpForecast = """
        [
          { "time_tag": "2026-12-08 12:00:00", "kp": 2.33 },
          { "time_tag": "2026-12-09 00:00:00", "kp": 3.00 },
          { "time_tag": "2026-12-09 06:00:00", "kp": 4.00 },
          { "time_tag": "2026-12-10 00:00:00", "kp": 5.00 }
        ]
        """;

    private const string SolarWind = """
        [
          { "time_tag": "2026-12-08T12:56:00", "active": false, "proton_speed": 300, "proton_density": 3.0 },
          { "time_tag": "2026-12-08T12:57:00", "active": true, "proton_speed": 420.5, "proton_density": 4.2 }
        ]
        """;

    private const string Alerts = """
        [
          { "message": "ALERT: Geomagnetic K-index of 5\nThreshold Reached: 2026 Dec 08" }
        ]
        """;

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 13, 0, 0, TimeSpan.Zero);

    private static PropagationService Service() => new(
        new HttpClient(new StubHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/json/planetary_k_index_1m.json" => KpNow,
            "/products/noaa-planetary-k-index.json" => KpThreeHourly,
            "/products/noaa-planetary-k-index-forecast.json" => KpForecast,
            "/json/rtsw/rtsw_wind_1m.json" => SolarWind,
            "/products/alerts.json" => Alerts,
            _ => "[]",
        })),
        () => Now);

    [Fact]
    public async Task TheReport_CarriesKpWindAndForecast()
    {
        var report = await Service().GetAsync();

        Assert.Equal(2.33, report.KpNow, 2);
        Assert.Equal(4.33, report.KpMax24h, 2);
        Assert.Equal(420.5, report.SolarWindKph, 1);
        Assert.Equal(4.2, report.SolarWindDensity, 1);
        Assert.Equal(2, report.Forecast.Count);
        Assert.Equal(4.0, report.Forecast[0].Kp, 1);
        Assert.Equal(5.0, report.Forecast[1].Kp, 1);
    }

    [Fact]
    public async Task ThePage_IsShortEnoughToReadOnTheAir()
    {
        var report = await Service().GetAsync();

        string page = string.Join("\n", PropagationService.Format(report));

        Assert.Contains("Kp 2.3 now, 4.3 in the last 24 hours", page);
        Assert.Contains("Solar wind 421 km/s", page);
        Assert.Contains("Kp 4.0", page);
        Assert.Contains("HF:", page);
        Assert.Contains("ALERT: Geomagnetic K-index of 5", page);
        Assert.Contains("Source: NOAA SWPC", page);
    }

    [Theory]
    [InlineData(1, "quiet")]
    [InlineData(3.5, "unsettled")]
    [InlineData(4.5, "active")]
    [InlineData(6, "storm")]
    public void AKpIndex_IsExplained(double kp, string word) =>
        Assert.Contains(word, PropagationService.BandHint(kp));

    [Fact]
    public async Task AnAlertWithNoKpData_StillAnswers()
    {
        // Every product down: the page must say so rather than throw at a
        // station that simply asked what the bands are doing.
        var service = new PropagationService(
            new HttpClient(new StubHttpHandler(_ => "[]")), () => Now);

        var report = await service.GetAsync();

        Assert.Equal(0, report.KpNow);
        Assert.Empty(report.Forecast);

        string page = string.Join("\n", PropagationService.Format(report));
        Assert.Contains("none published yet", page);
    }
}
