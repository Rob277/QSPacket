using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QSPacket.Core.Internet;

/// <summary>One port as the status page shows it.</summary>
/// <param name="Number">The port number the node uses.</param>
/// <param name="Id">The sysop's name for the port.</param>
/// <param name="Up">True when the port is open.</param>
/// <param name="State">A short word: "up", or the reason it is down.</param>
public sealed record WebStatusPort(
    int Number,
    string Id,
    bool Up,
    string State,
    long FramesTx,
    long FramesRx,
    long Bad);

/// <summary>One station heard lately.</summary>
public sealed record WebStatusHeard(string Call, int Port, string When);

/// <summary>
/// Everything the status page says, gathered once per request.
/// <para>
/// A snapshot holds counts and state only. It is deliberately not the node's
/// state itself: the page must not be able to reach a message, a password or a
/// user note by accident, and a test can hand it whatever it likes.
/// </para>
/// </summary>
public sealed record WebStatusSnapshot(
    string NodeCall,
    string NodeAlias,
    string Locator,
    string Uptime,
    IReadOnlyList<WebStatusPort> Ports,
    IReadOnlyList<WebStatusHeard> Heard,
    int MailHeld,
    int MailPending,
    string Today,
    long FramesTx,
    long FramesRx,
    int Stations,
    int Connects,
    int ConnectsRefused,
    int Messages,
    int ForwardsOk,
    int ForwardsFailed)
{
    /// <summary>Ports open out of the total.</summary>
    [JsonIgnore]
    public int PortsUp => Ports.Count(p => p.Up);
}

/// <summary>
/// Renders the read-only status page.
/// <para>
/// The page is a pure function of a snapshot, so what a stranger can read is
/// decided in one place and tested without a socket. Every value is escaped,
/// because a call sign is something another station typed, not something this
/// node controls.
/// </para>
/// </summary>
public static class WebStatusPage
{
    public const string HtmlContentType = "text/html; charset=utf-8";

    public const string JsonContentType = "application/json; charset=utf-8";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        WriteIndented = true,
    };

    /// <summary>The page itself. ASCII only, and no reference to anything off this node.</summary>
    public static string Html(WebStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var html = new StringBuilder(4096);

        html.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n");
        html.Append("<meta charset=\"utf-8\">\n");
        html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        html.Append("<title>").Append(Esc(snapshot.NodeCall)).Append(" status</title>\n");
        html.Append("<style>\n");
        html.Append("body{font-family:system-ui,sans-serif;margin:2rem;color:#111;background:#fff}\n");
        html.Append("h1{font-size:1.4rem;margin:0 0 .2rem}\n");
        html.Append("p.sub{margin:0 0 1.5rem;color:#555}\n");
        html.Append("table{border-collapse:collapse;margin:0 0 1.5rem;min-width:22rem}\n");
        html.Append("th,td{text-align:left;padding:.25rem .8rem .25rem 0;border-bottom:1px solid #ddd}\n");
        html.Append("th{font-weight:600;color:#333}\n");
        html.Append("h2{font-size:1rem;margin:1.4rem 0 .4rem}\n");
        html.Append("footer{margin-top:2rem;color:#777;font-size:.85rem}\n");
        html.Append("</style>\n</head>\n<body>\n");

        html.Append("<h1>").Append(Esc(snapshot.NodeCall)).Append("</h1>\n");
        html.Append("<p class=\"sub\">")
            .Append(Esc(snapshot.NodeAlias)).Append(" &middot; ")
            .Append(Esc(snapshot.Locator)).Append(" &middot; up ")
            .Append(Esc(snapshot.Uptime))
            .Append("</p>\n");

        html.Append("<h2>Ports</h2>\n<table>\n<tr><th>Port</th><th>State</th><th>TX</th><th>RX</th><th>Bad</th></tr>\n");
        if (snapshot.Ports.Count == 0)
        {
            html.Append("<tr><td colspan=\"5\">No ports are configured.</td></tr>\n");
        }
        else
        {
            foreach (WebStatusPort port in snapshot.Ports)
            {
                html.Append("<tr><td>").Append(port.Number.ToString(CultureInfo.InvariantCulture))
                    .Append(' ').Append(Esc(port.Id))
                    .Append("</td><td>").Append(Esc(port.State))
                    .Append("</td><td>").Append(N(port.FramesTx))
                    .Append("</td><td>").Append(N(port.FramesRx))
                    .Append("</td><td>").Append(N(port.Bad))
                    .Append("</td></tr>\n");
            }
        }
        html.Append("</table>\n");

        html.Append("<p>").Append(snapshot.PortsUp.ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(snapshot.Ports.Count.ToString(CultureInfo.InvariantCulture))
            .Append(" ports up.</p>\n");

        html.Append("<h2>Heard</h2>\n<table>\n<tr><th>Station</th><th>Port</th><th>Heard</th></tr>\n");
        if (snapshot.Heard.Count == 0)
        {
            html.Append("<tr><td colspan=\"3\">No stations have been heard yet.</td></tr>\n");
        }
        else
        {
            foreach (WebStatusHeard heard in snapshot.Heard)
            {
                html.Append("<tr><td>").Append(Esc(heard.Call))
                    .Append("</td><td>").Append(heard.Port.ToString(CultureInfo.InvariantCulture))
                    .Append("</td><td>").Append(Esc(heard.When))
                    .Append("</td></tr>\n");
            }
        }
        html.Append("</table>\n");

        html.Append("<h2>Mail</h2>\n<p>")
            .Append(snapshot.MailHeld.ToString(CultureInfo.InvariantCulture)).Append(" held, ")
            .Append(snapshot.MailPending.ToString(CultureInfo.InvariantCulture))
            .Append(" waiting to forward.</p>\n");

        html.Append("<h2>Today (").Append(Esc(snapshot.Today)).Append(")</h2>\n<p>")
            .Append(N(snapshot.FramesTx)).Append(" frames out, ").Append(N(snapshot.FramesRx))
            .Append(" in, ").Append(snapshot.Stations.ToString(CultureInfo.InvariantCulture))
            .Append(" stations, ").Append(snapshot.Connects.ToString(CultureInfo.InvariantCulture))
            .Append(" connects (").Append(snapshot.ConnectsRefused.ToString(CultureInfo.InvariantCulture))
            .Append(" refused), ").Append(snapshot.Messages.ToString(CultureInfo.InvariantCulture))
            .Append(" messages, forwards ").Append(snapshot.ForwardsOk.ToString(CultureInfo.InvariantCulture))
            .Append('/').Append(snapshot.ForwardsFailed.ToString(CultureInfo.InvariantCulture))
            .Append(".</p>\n");

        html.Append("<footer>Read-only status page. Counts and state only.</footer>\n");
        html.Append("</body>\n</html>\n");

        return html.ToString();
    }

    /// <summary>The same fields as JSON, for anything that wants numbers.</summary>
    public static string Json(WebStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, JsonOptions);
    }

    /// <summary>
    /// Escapes text for HTML. Everything from the node goes through here, so a
    /// call sign with an angle bracket cannot start a tag.
    /// </summary>
    public static string Esc(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var escaped = new StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            switch (c)
            {
                case '&': escaped.Append("&amp;"); break;
                case '<': escaped.Append("&lt;"); break;
                case '>': escaped.Append("&gt;"); break;
                case '"': escaped.Append("&quot;"); break;
                case '\'': escaped.Append("&#39;"); break;
                default:
                    // Control characters have no place in a page and can be used
                    // to hide text from a reader, so they are dropped.
                    if (c >= ' ' && c <= '~') escaped.Append(c);
                    break;
            }
        }

        return escaped.ToString();
    }

    private static string N(long value) =>
        value.ToString("N0", CultureInfo.InvariantCulture);
}
