using System.Globalization;
using System.Text.Json;

namespace QSPacket.Core.Internet;

/// <summary>One day's forecast Kp.</summary>
public sealed record KpDay(DateOnly Date, double Kp);

/// <summary>Space weather as the node last read it, in units an operator uses.</summary>
public sealed record PropagationReport(
    double KpNow,
    double KpMax24h,
    IReadOnlyList<KpDay> Forecast,
    double SolarWindKph,
    double SolarWindDensity,
    IReadOnlyList<string> Alerts,
    DateTimeOffset RetrievedAt);

/// <summary>
/// HF propagation conditions, from NOAA's Space Weather Prediction Center.
/// <para>
/// SWPC publishes static JSON with no key and a public-domain licence, which is
/// what makes a PROP command possible on a node with no accounts anywhere. The
/// answer is the part an operator acts on: the Kp index now, the worst of the
/// last day, what is forecast for the next three, and the solar wind driving it.
/// </para>
/// <para>
/// The product formats changed in 2026, from an array of rows with a header to
/// JSON objects, and some old paths were withdrawn. Reading both shapes here
/// means a schema change on their side does not silence the node.
/// </para>
/// </summary>
public sealed class PropagationService
{
    /// <summary>The Kp index moves every three hours at best; ten minutes is generous.</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);

    private const string KpNowUrl = "https://services.swpc.noaa.gov/json/planetary_k_index_1m.json";
    private const string Kp3HourUrl = "https://services.swpc.noaa.gov/products/noaa-planetary-k-index.json";
    private const string KpForecastUrl = "https://services.swpc.noaa.gov/products/noaa-planetary-k-index-forecast.json";
    private const string SolarWindUrl = "https://services.swpc.noaa.gov/json/rtsw/rtsw_wind_1m.json";
    private const string AlertsUrl = "https://services.swpc.noaa.gov/products/alerts.json";

    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private (DateTimeOffset At, PropagationReport Report)? _cached;

    public PropagationService(HttpClient? http = null, Func<DateTimeOffset>? clock = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Reads the current conditions. Throws when the Kp sources are unreachable.</summary>
    public async Task<PropagationReport> GetAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_cached is { } hit && _clock() - hit.At < CacheLifetime) return hit.Report;
        }

        var now = _clock();

        // Kp is the headline; without it the report would say nothing worth a
        // station's air time, so its failure is the one that propagates.
        var minuteRows = await ReadRowsAsync(KpNowUrl, cancellationToken).ConfigureAwait(false);
        var threeHourRows = await ReadRowsAsync(Kp3HourUrl, cancellationToken).ConfigureAwait(false);
        var forecastRows = await ReadRowsAsync(KpForecastUrl, cancellationToken).ConfigureAwait(false);
        var windRows = await ReadRowsAsync(SolarWindUrl, cancellationToken).ConfigureAwait(false);
        var alertRows = await ReadRowsAsync(AlertsUrl, cancellationToken).ConfigureAwait(false);

        double kpNow = minuteRows
            .Select(row => Number(row, "kp_index", "kp"))
            .LastOrDefault(value => value is not null) ?? 0;

        // Eight three-hour slots is the last twenty-four hours.
        var recent = threeHourRows
            .Select(row => Number(row, "kp", "Kp"))
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToList();

        double kpMax24h = recent.Count > 0 ? recent.Skip(Math.Max(0, recent.Count - 8)).Max() : kpNow;

        var forecast = new List<KpDay>();

        foreach (var row in forecastRows)
        {
            if (!TryTime(row, out var at) || at <= now) continue;

            double? kp = Number(row, "kp", "Kp");
            if (kp is null) continue;

            var date = DateOnly.FromDateTime(at.UtcDateTime);

            var existing = forecast.FindIndex(day => day.Date == date);

            if (existing < 0) forecast.Add(new KpDay(date, kp.Value));
            else if (kp.Value > forecast[existing].Kp) forecast[existing] = new KpDay(date, kp.Value);
        }

        var wind = windRows.LastOrDefault(row => Flag(row, "active"));

        var alerts = alertRows
            .Select(row => Text(row, "message", "product_id"))
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .Select(message => message!.Split('\n')[0].Trim())
            .Where(headline => headline.Length > 0)
            .Select(headline => headline.Length > 70 ? headline[..67] + "..." : headline)
            .ToList();

        var report = new PropagationReport(
            kpNow,
            kpMax24h,
            forecast.Take(3).ToList(),
            wind is null ? 0 : Number(wind, "proton_speed") ?? 0,
            wind is null ? 0 : Number(wind, "proton_density") ?? 0,
            alerts.Take(2).ToList(),
            now);

        lock (_gate) _cached = (now, report);

        return report;
    }

    /// <summary>The lines a station sees.</summary>
    public static IReadOnlyList<string> Format(PropagationReport report)
    {
        var lines = new List<string>
        {
            $"Space weather at {report.RetrievedAt:HH:mm} UTC",
            $"Kp {report.KpNow:0.0} now, {report.KpMax24h:0.0} in the last 24 hours",
        };

        if (report.SolarWindKph > 0)
            lines.Add($"Solar wind {report.SolarWindKph:0} km/s, density {report.SolarWindDensity:0.0} p/cm3");

        if (report.Forecast.Count > 0)
        {
            string days = string.Join(", ", report.Forecast.Select(day =>
                $"{day.Date:dd MMM} Kp {day.Kp:0.0}"));

            lines.Add($"Forecast: {days}");
        }
        else
        {
            lines.Add("Forecast: none published yet.");
        }

        lines.Add(BandHint(report.KpNow));

        if (report.Alerts.Count > 0)
            lines.Add($"Alerts: {string.Join("; ", report.Alerts)}");
        else
            lines.Add("Alerts: none.");

        lines.Add("Source: NOAA SWPC");

        return lines;
    }

    /// <summary>What a Kp index means for HF, in one line.</summary>
    public static string BandHint(double kp) => kp switch
    {
        < 3 => "HF: quiet, paths should be normal.",
        < 4 => "HF: unsettled, expect fading on high-latitude paths.",
        < 5 => "HF: active, conditions poor at times.",
        _ => "HF: storm, poor on most paths and unusable over the poles.",
    };

    private async Task<List<Dictionary<string, JsonElement>>> ReadRowsAsync(
        string url, CancellationToken cancellationToken)
    {
        try
        {
            string json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);

            using var document = JsonDocument.Parse(json);
            return Rows(document.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            // One product being down must not cost the station the rest of the
            // page: a Kp index with no solar wind is still worth having.
            return [];
        }
    }

    /// <summary>
    /// Reads either shape SWPC has used: a list of objects, or rows where the
    /// first row names the columns.
    /// </summary>
    private static List<Dictionary<string, JsonElement>> Rows(JsonElement root)
    {
        var rows = new List<Dictionary<string, JsonElement>>();

        if (root.ValueKind != JsonValueKind.Array) return rows;

        var items = root.EnumerateArray().ToList();
        if (items.Count == 0) return rows;

        if (items[0].ValueKind == JsonValueKind.Array)
        {
            var header = items[0].EnumerateArray()
                .Select(cell => cell.GetString() ?? "")
                .ToList();

            foreach (var item in items.Skip(1))
            {
                if (item.ValueKind != JsonValueKind.Array) continue;

                var cells = item.EnumerateArray().ToList();
                var row = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

                // Clone: the document is disposed when this method returns, and
                // a JsonElement that outlives it throws when it is read.
                for (int i = 0; i < header.Count && i < cells.Count; i++)
                    row[header[i]] = cells[i].Clone();

                rows.Add(row);
            }

            return rows;
        }

        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var row = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

            foreach (var property in item.EnumerateObject())
                row[property.Name] = property.Value.Clone();

            rows.Add(row);
        }

        return rows;
    }

    private static double? Number(Dictionary<string, JsonElement> row, params string[] names)
    {
        foreach (string name in names)
        {
            if (!row.TryGetValue(name, out var value)) continue;

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
                return number;

            if (value.ValueKind == JsonValueKind.String &&
                double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                return number;
        }

        return null;
    }

    private static string? Text(Dictionary<string, JsonElement> row, params string[] names)
    {
        foreach (string name in names)
        {
            if (row.TryGetValue(name, out var value) &&
                value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
                return value.GetString();
        }

        return null;
    }

    private static bool Flag(Dictionary<string, JsonElement> row, string name)
    {
        if (!row.TryGetValue(name, out var value)) return false;

        return value.ValueKind == JsonValueKind.True ||
               (value.ValueKind == JsonValueKind.String &&
                bool.TryParse(value.GetString(), out bool flag) && flag);
    }

    private static bool TryTime(Dictionary<string, JsonElement> row, out DateTimeOffset at)
    {
        at = default;

        string? text = Text(row, "time_tag", "time", "Time");

        if (text is null) return false;

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at);
    }
}
