using System.Globalization;
using System.Text.Json;

namespace QSPacket.Core.Internet;

/// <summary>One day of the forecast, in the units a packet operator expects.</summary>
public sealed record WeatherDay(DateOnly Date, string Conditions, double MinC, double MaxC, int PrecipitationChance);

/// <summary>What the weather service last reported, already in readable units.</summary>
public sealed record WeatherReport(
    double Latitude,
    double Longitude,
    string Conditions,
    double TemperatureC,
    double FeelsLikeC,
    int Humidity,
    double WindKph,
    int WindDegrees,
    double PrecipitationMm,
    IReadOnlyList<WeatherDay> Days,
    DateTimeOffset RetrievedAt);

/// <summary>
/// Weather for a position, from Open-Meteo.
/// <para>
/// Open-Meteo needs no key, which is why it is the source: a node that has to
/// be configured with a paid API key before it can say what the weather is
/// doing is a node whose WX command never works. Its free tier is for
/// non-commercial use and allows far more calls than a radio node will ever
/// make, and the answer is cached so a station asking twice costs one fetch.
/// </para>
/// <para>
/// The report carries only what fits on a packet screen. The full forecast is
/// 16 days of hourly data; a station on 1200 baud wants today and tomorrow.
/// </para>
/// </summary>
public sealed class WeatherService
{
    /// <summary>How long an answer is reused. The model itself updates hourly.</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);

    private const string Endpoint = "https://api.open-meteo.com/v1/forecast";

    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, (DateTimeOffset At, WeatherReport Report)> _cache = [];
    private readonly object _gate = new();

    /// <param name="http">Shared client. The caller manages its lifetime.</param>
    /// <param name="clock">Time source, so caching can be tested without waiting.</param>
    public WeatherService(HttpClient? http = null, Func<DateTimeOffset>? clock = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Fetches the current conditions and a short forecast.</summary>
    /// <exception cref="HttpRequestException">The service could not be reached.</exception>
    /// <exception cref="JsonException">The answer was not the JSON expected.</exception>
    public async Task<WeatherReport> GetAsync(
        double latitude, double longitude, CancellationToken cancellationToken = default)
    {
        string key = FormattableString.Invariant($"{latitude:F2},{longitude:F2}");

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached) && _clock() - cached.At < CacheLifetime)
                return cached.Report;
        }

        string url = FormattableString.Invariant(
            $"{Endpoint}?latitude={latitude:F3}&longitude={longitude:F3}") +
            "&current=temperature_2m,apparent_temperature,relative_humidity_2m,precipitation,weather_code,wind_speed_10m,wind_direction_10m" +
            "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
            "&forecast_days=3&timezone=UTC";

        string json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);

        WeatherReport report;

        using (var document = JsonDocument.Parse(json))
        {
            var root = document.RootElement;

            if (!root.TryGetProperty("current", out var current))
                throw new JsonException("The weather service returned no current conditions.");

            var days = new List<WeatherDay>();

            if (root.TryGetProperty("daily", out var daily) &&
                daily.TryGetProperty("time", out var times) &&
                times.ValueKind == JsonValueKind.Array)
            {
                var max = daily.GetProperty("temperature_2m_max");
                var min = daily.GetProperty("temperature_2m_min");
                var codes = daily.GetProperty("weather_code");
                var chances = daily.TryGetProperty("precipitation_probability_max", out var c) ? c : default;

                for (int i = 0; i < times.GetArrayLength() && i < 3; i++)
                {
                    if (!DateOnly.TryParse(times[i].GetString(), CultureInfo.InvariantCulture, out var date))
                        continue;

                    days.Add(new WeatherDay(
                        date,
                        Condition((int)Number(codes, i)),
                        Number(min, i),
                        Number(max, i),
                        (int)Number(chances, i)));
                }
            }

            report = new WeatherReport(
                latitude,
                longitude,
                Condition((int)Number(current, "weather_code")),
                Number(current, "temperature_2m"),
                Number(current, "apparent_temperature"),
                (int)Number(current, "relative_humidity_2m"),
                Number(current, "wind_speed_10m"),
                (int)Number(current, "wind_direction_10m"),
                Number(current, "precipitation"),
                days,
                _clock());
        }

        lock (_gate) _cache[key] = (_clock(), report);

        return report;
    }

    /// <summary>The lines a station sees. Short enough to read at 1200 baud.</summary>
    public static IReadOnlyList<string> Format(WeatherReport report, string? place = null)
    {
        var lines = new List<string>
        {
            $"Weather for {place ?? Maidenhead.FromPosition(report.Latitude, report.Longitude)}" +
            $" ({Position(report.Latitude, report.Longitude)}) at {report.RetrievedAt:HH:mm} UTC",
            $"Now {report.TemperatureC:0}C (feels {report.FeelsLikeC:0}C), {report.Conditions}, " +
            $"humidity {report.Humidity}%",
            $"Wind {report.WindKph:0} km/h from {CompassPoint(report.WindDegrees)} " +
            $"({report.WindDegrees:000}), rain {report.PrecipitationMm:0.0} mm",
        };

        foreach (var day in report.Days.Take(2))
        {
            string label = day.Date == DateOnly.FromDateTime(report.RetrievedAt.LocalDateTime)
                ? "Today"
                : day.Date.ToString("dd MMM", CultureInfo.InvariantCulture);

            lines.Add($"{label}: {day.MinC:0} to {day.MaxC:0}C, {day.Conditions}, {day.PrecipitationChance}% rain");
        }

        // Open-Meteo's licence is CC-BY: the attribution travels with the data.
        lines.Add("Source: Open-Meteo.com");

        return lines;
    }

    /// <summary>WMO weather interpretation codes, in the words a station can use.</summary>
    public static string Condition(int code) => code switch
    {
        0 => "clear sky",
        1 => "mainly clear",
        2 => "partly cloudy",
        3 => "overcast",
        45 or 48 => "fog",
        51 or 53 or 55 => "drizzle",
        56 or 57 => "freezing drizzle",
        61 or 63 or 65 => "rain",
        66 or 67 => "freezing rain",
        71 or 73 or 75 => "snow",
        77 => "snow grains",
        80 or 81 or 82 => "rain showers",
        85 or 86 => "snow showers",
        95 => "thunderstorm",
        96 or 99 => "thunderstorm with hail",
        _ => "no report",
    };

    /// <summary>Sixteen compass points, which is as fine as a forecast deserves.</summary>
    public static string CompassPoint(int degrees)
    {
        string[] points =
        [
            "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE",
            "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW",
        ];

        int index = (int)Math.Round(((degrees % 360) + 360) % 360 / 22.5) % 16;

        return points[index];
    }

    private static string Position(double latitude, double longitude)
    {
        string ns = latitude >= 0 ? "N" : "S";
        string ew = longitude >= 0 ? "E" : "W";

        return FormattableString.Invariant(
            $"{Math.Abs(latitude):0.0}{ns} {Math.Abs(longitude):0.0}{ew}");
    }

    private static double Number(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(name, out var value)) return 0;

        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)
            ? number
            : 0;
    }

    private static double Number(JsonElement element, int index)
    {
        if (element.ValueKind != JsonValueKind.Array || index >= element.GetArrayLength()) return 0;

        var value = element[index];

        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)
            ? number
            : 0;
    }
}
