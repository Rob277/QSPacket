using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The Open-Meteo answer is parsed into the few numbers a station is shown.
/// The fixture is a real response shape, including a day whose rain
/// probability is present for only some days, because that is where a parser
/// usually fails.
/// </summary>
public sealed class WeatherServiceTests
{
    private const string Json = """
        {
          "current": {
            "temperature_2m": 11.4,
            "apparent_temperature": 9.8,
            "relative_humidity_2m": 76,
            "precipitation": 0.2,
            "weather_code": 3,
            "wind_speed_10m": 14.2,
            "wind_direction_10m": 225
          },
          "daily": {
            "time": ["2026-12-08", "2026-12-09", "2026-12-10"],
            "weather_code": [3, 61, 0],
            "temperature_2m_max": [13.1, 11.0, 9.4],
            "temperature_2m_min": [4.2, 3.1, 1.0],
            "precipitation_probability_max": [20, 60, null]
          }
        }
        """;

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 30, 0, TimeSpan.Zero);

    private readonly StubHttpHandler _handler = new(_ => Json);
    private readonly WeatherService _service;

    public WeatherServiceTests() =>
        _service = new WeatherService(new HttpClient(_handler), () => Now);

    [Fact]
    public async Task AResponse_BecomesAReadableReport()
    {
        var report = await _service.GetAsync(51.5, -1.25);

        Assert.Equal("overcast", report.Conditions);
        Assert.Equal(11.4, report.TemperatureC, 1);
        Assert.Equal(76, report.Humidity);
        Assert.Equal(14.2, report.WindKph, 1);
        Assert.Equal(3, report.Days.Count);
        Assert.Equal("rain", report.Days[1].Conditions);
        Assert.Equal(60, report.Days[1].PrecipitationChance);
        Assert.Equal(0, report.Days[2].PrecipitationChance);
    }

    [Fact]
    public async Task ThePage_SaysWhatAStationNeeds()
    {
        var report = await _service.GetAsync(51.5, -1.25);

        string page = string.Join("\n", WeatherService.Format(report, "IO91"));

        Assert.Contains("Weather for IO91", page);
        Assert.Contains("overcast", page);
        Assert.Contains("11C", page);
        Assert.Contains("SW", page);
        Assert.Contains("Today: 4 to 13C", page);
        Assert.Contains("Source: Open-Meteo.com", page);
    }

    [Fact]
    public async Task AskingTwiceWithinTenMinutes_CostsOneFetch()
    {
        await _service.GetAsync(51.5, -1.25);
        await _service.GetAsync(51.5, -1.25);

        Assert.Equal(1, _handler.Calls);
    }

    [Fact]
    public async Task DifferentPositions_AreCachedSeparately()
    {
        await _service.GetAsync(51.5, -1.25);
        await _service.GetAsync(40.5, -74.5);

        Assert.Equal(2, _handler.Calls);
    }

    [Theory]
    [InlineData(0, "clear sky")]
    [InlineData(61, "rain")]
    [InlineData(95, "thunderstorm")]
    [InlineData(1234, "no report")]
    public void WeatherCodes_AreSpokenInWords(int code, string expected) =>
        Assert.Equal(expected, WeatherService.Condition(code));

    [Theory]
    [InlineData(0, "N")]
    [InlineData(90, "E")]
    [InlineData(225, "SW")]
    [InlineData(350, "N")]
    public void WindDirections_UseSixteenPoints(int degrees, string expected) =>
        Assert.Equal(expected, WeatherService.CompassPoint(degrees));
}
