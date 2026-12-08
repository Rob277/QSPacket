using System.Text.Json;
using QSPacket.Core.Config;
using QSPacket.Core.Internet;
using QSPacket.Core.Rms;

namespace QSPacket.Core.Services;

/// <summary>
/// The node's small text applications. A station reaches one by dialling the
/// application's callsign or by typing its alias at the node prompt.
/// <para>
/// Each answers from the node's own live data - the stations connected, what
/// has been heard, the mailbox's bulletins - so none of them can show a stale
/// or invented answer. The mailbox and the chat room are larger services with
/// their own state and live in their own places.
/// </para>
/// </summary>
public sealed partial class NodeCommandServer
{
    /// <summary>
    /// The aliases answered from this file. Each answers from live data: the
    /// node's own tables, or a fetched weather, space-weather or cluster page.
    /// </summary>
    private static readonly string[] TextApplicationAliases =
        ["INFO", "HELP", "WHO", "HEARD", "NETLOG", "TALK", "SYSOP", "WX", "PROP", "DX", "RMS"];

    /// <summary>Weather lookups behind WX, when the host has started one.</summary>
    public WeatherService? Weather { get; set; }

    /// <summary>Space weather behind PROP, when the host has started one.</summary>
    public PropagationService? Propagation { get; set; }

    /// <summary>The DX cluster feed behind DX, when one is configured and running.</summary>
    public DxClusterService? Dx { get; set; }

    /// <summary>
    /// Words the sysop wants said on the INFO page: node news, opening hours,
    /// who to contact. Null when there is no page written.
    /// </summary>
    public Func<string?>? InfoText { get; set; }

    private static bool IsTextApp(ApplicationConfig application) =>
        TextApplicationAliases.Contains(application.Alias, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Puts a station into an application, whether it dialled the callsign or
    /// typed the alias, and shows the first page so the station is not left
    /// looking at an empty prompt.
    /// </summary>
    private void EnterApp(
        StationContext context, ApplicationConfig application, string[]? arguments = null)
    {
        context.Mode = StationMode.App;
        context.App = application.Alias.ToUpperInvariant();

        // A command-only slot may have no callsign of its own. Naming the node
        // then is honest: the station reached the application through it.
        // A command-only application has no callsign on the air. Naming one
        // would invent an address a station could dial and never reach, so the
        // banner says only what it is. A station that reached it by typing its
        // alias can see the node's own call in the prompt below.
        string at = application.AnswersOnSsid
            ? application.Callsign.Trim().ToUpperInvariant()
            : "";

        Send(context, "");
        Send(context, at.Length > 0 ? $"*** {context.App} at {at} ***" : $"*** {context.App} ***");

        switch (context.App)
        {
            case "TALK":
                Send(context, "Talk to one station at a time. TALK <callsign> picks who; then type.");
                Send(context, $"WHO lists who is here. BYE leaves. You are {context.Callsign}.");
                break;

            case "NETLOG":
                AppNetlog(context, arguments ?? []);
                break;

            default:
                // The rest of the line that entered the application is its
                // first command, so "WX IO91" works from the node prompt
                // rather than being entered and then ignored.
                AppPage(context, arguments ?? []);
                break;
        }

        // A page that had to fetch something sends its own prompt when the
        // answer arrives, so a station is not told to type while it waits.
        if (!context.Busy) SendPrompt(context);
    }

    /// <summary>Handles one line typed inside an application.</summary>
    private void HandleAppLine(StationContext context, string line)
    {
        string trimmed = line.Trim();
        string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string command = parts.Length > 0 ? parts[0].ToUpperInvariant() : "";

        if (command is "BYE" or "Q" or "QUIT" or "EXIT")
        {
            context.Mode = StationMode.Node;
            context.App = "";
            context.TalkPartner = null;
            HandleBye(context);
            return;
        }

        if (context.App == "NETLOG")
            AppNetlog(context, parts);
        else if (context.App == "TALK")
            AppTalk(context, command, trimmed, parts);
        else
            AppPage(context, parts);

        if (!context.Busy) SendPrompt(context);
    }

    private void AppPage(StationContext context, string[] parts)
    {
        string command = parts.Length > 0 ? parts[0].ToUpperInvariant() : "";

        if (command is "HELP" or "H" or "?")
        {
            Send(context, $"This is {context.App}. Commands:");
            Send(context, context.App switch
            {
                "TALK" => "  TALK <call>  pick a station; plain text goes to them; WHO; BYE",
                "NETLOG" => "  L list bulletins, R <n> read one, BYE",
                "WX" => "  WX weather here, WX <grid> elsewhere, H this help, BYE leaves",
                "PROP" => "  PROP current HF conditions, R refresh, BYE leaves",
                "DX" => "  DX latest spots, POST <khz> <call> <comment> posts one, F <band|call> filter, BYE leaves",
                "RMS" => "  T status, TEST dials the gateway over loopback, BYE leaves",
                _ => "  H this help, BYE leaves",
            });
            return;
        }

        switch (context.App)
        {
            case "INFO":
                SendInfoPage(context);
                break;

            case "HELP":
                SendHelp(context);
                break;

            case "WHO":
                SendWhoPage(context);
                break;

            case "HEARD":
                SendHeardPage(context, parts.Length > 1 ? parts[1] : null);
                break;

            case "SYSOP":
                SendSysopPage(context);
                break;

            case "WX":
                AppWeather(context, parts);
                break;

            case "PROP":
                AppPropagation(context);
                break;

            case "DX":
                AppDx(context, parts);
                break;

            case "RMS":
                AppRms(context, parts);
                break;

            default:
                Send(context, $"Nothing answers to {context.App} here. BYE leaves.");
                break;
        }
    }

    // ---------------------------------------------------------- internet pages

    /// <summary>
    /// Weather here, or for a grid square the station names. The fetch runs in
    /// the background: a station must not hold the node's input path while the
    /// internet answers, and the prompt is sent when the page is ready.
    /// </summary>
    private void AppWeather(StationContext context, string[] parts)
    {
        if (Weather is null)
        {
            Send(context, "WX is not available on this node.");
            return;
        }

        string grid = (parts.Length > 1 ? parts[1] : _config().Locator).Trim().ToUpperInvariant();

        if (grid.Length == 0)
        {
            Send(context, "This node has no locator set, so it does not know where it is.");
            Send(context, "Ask for a square instead: WX IO91.");
            return;
        }

        if (!Maidenhead.TryParse(grid, out double latitude, out double longitude))
        {
            Send(context, $"'{grid}' is not a Maidenhead locator. Example: WX IO91WM.");
            return;
        }

        if (context.Busy)
        {
            Send(context, "Still waiting for the last request.");
            return;
        }

        context.Busy = true;
        Send(context, $"Fetching weather for {grid} ...");

        _ = SendWeatherAsync(context, grid, latitude, longitude);
    }

    private async Task SendWeatherAsync(StationContext context, string grid, double latitude, double longitude)
    {
        try
        {
            var report = await Weather!.GetAsync(latitude, longitude).ConfigureAwait(false);

            foreach (var line in WeatherService.Format(report, grid)) Send(context, line);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            Send(context, $"Weather is unavailable: {ex.Message}");
        }
        finally
        {
            context.Busy = false;
            SendPrompt(context);
        }
    }

    /// <summary>HF conditions now, from NOAA's space weather service.</summary>
    private void AppPropagation(StationContext context)
    {
        if (Propagation is null)
        {
            Send(context, "PROP is not available on this node.");
            return;
        }

        if (context.Busy)
        {
            Send(context, "Still waiting for the last request.");
            return;
        }

        context.Busy = true;
        Send(context, "Fetching space weather ...");

        _ = SendPropagationAsync(context);
    }

    private async Task SendPropagationAsync(StationContext context)
    {
        try
        {
            var report = await Propagation!.GetAsync().ConfigureAwait(false);

            foreach (var line in PropagationService.Format(report)) Send(context, line);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            Send(context, $"Propagation is unavailable: {ex.Message}");
        }
        finally
        {
            context.Busy = false;
            SendPrompt(context);
        }
    }

    /// <summary>
    /// The spots the cluster has sent, and posting one of your own. Reading
    /// costs no air time on the internet because the feed runs in the background;
    /// posting writes through that same live connection, which is the only
    /// submission path a DX cluster offers.
    /// </summary>
    private void AppDx(StationContext context, string[] parts)
    {
        // "DX POST ..." at the node prompt arrives with the alias in front;
        // inside the application the same words start at parts[0].
        string[] args = parts.Length > 0 && parts[0].Equals("DX", StringComparison.OrdinalIgnoreCase)
            ? parts[1..]
            : parts;

        string command = args.Length > 0 ? args[0].ToUpperInvariant() : "DX";

        if (command is "POST" or "SPOT")
        {
            AppDxPost(context, args);
            return;
        }

        if (command is "F" or "FILTER")
        {
            context.DxFilter = args.Length > 1 ? args[1].ToUpperInvariant() : "";

            Send(context, context.DxFilter.Length == 0
                ? "Filter cleared."
                : $"Showing spots for {context.DxFilter}.");

            command = "DX";
        }

        if (Dx is null)
        {
            Send(context, "The DX cluster feed is not running.");
            Send(context, "Setup > Network sets DXCLUSTER and the host; File > Applications switches DX on.");
            return;
        }

        var spots = Dx.Matching(context.DxFilter);

        Send(context, $"{Dx.Host}:{Dx.Port} {Dx.Status}" +
                      (Dx.LastError is null ? "" : $" ({Dx.LastError})"));

        if (spots.Count == 0)
        {
            Send(context, Dx.IsConnected ? "No spots since this feed connected." : "No spots held.");
            return;
        }

        foreach (var spot in spots.Take(15)) Send(context, spot.Format());
    }

    /// <summary>
    /// Posts a spot the station heard. Validation happens in the cluster
    /// service so the app and any future caller refuse the same things.
    /// </summary>
    private void AppDxPost(StationContext context, string[] parts)
    {
        if (Dx is null)
        {
            Send(context, "The DX cluster feed is not running, so there is nowhere to post.");
            return;
        }

        if (parts.Length < 4 ||
            !double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double khz))
        {
            Send(context, "Usage: POST <frequency in kHz> <callsign> <comment>");
            Send(context, "Example: POST 14025.0 K1ABC Strong into New England");
            return;
        }

        string call = parts[2].ToUpperInvariant();
        string comment = string.Join(' ', parts.Skip(3));

        if (context.Busy)
        {
            Send(context, "Still waiting for the last request.");
            return;
        }

        context.Busy = true;
        _ = SendDxPostAsync(context, call, khz, comment);
    }

    private async Task SendDxPostAsync(
        StationContext context, string call, double khz, string comment)
    {
        try
        {
            Send(context, await Dx!.SendSpotAsync(call, khz, comment).ConfigureAwait(false));
        }
        finally
        {
            context.Busy = false;
            SendPrompt(context);
        }
    }

    /// <summary>
    /// What the gateway is waiting for, or TEST to run a session against it.
    /// <para>
    /// The word arrives differently depending on the way in: "RMS TEST" at the
    /// node prompt is two tokens, while TEST typed inside the application is
    /// one. Both must run the same session, or the help text and the code
    /// disagree about what TEST does.
    /// </para>
    /// </summary>
    private void AppRms(StationContext context, string[] parts)
    {
        string verb = (parts.Length > 1 ? parts[1] : parts.Length > 0 ? parts[0] : "")
            .ToUpperInvariant();

        if (verb is "TEST" or "SELFTEST")
        {
            AppRmsTest(context);
            return;
        }

        var application = _config().Applications.FirstOrDefault(a =>
            a.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase));

        string callsign = application?.Callsign.Trim().ToUpperInvariant() ?? "";

        // The login credential is the account's Winlink password. The API
        // access key is a different thing and does not sign anyone in.
        bool hasCmsPassword = _config().CmsPassword.Length > 0;

        foreach (var line in RmsSetup.Status(
                     callsign, _config().WinlinkRmsEnabled, hasCmsPassword,
                     p2pReady: Rms is not null,
                     cmsReady: hasCmsPassword && _config().CmsPollMinutes > 0))
            Send(context, line);
    }

    /// <summary>
    /// Dials this node's own gateway over loopback and shows the B2F session it
    /// ran, so a sysop with no radio, no Winlink key and no second station can
    /// see whether the gateway works. The session is made against a temporary
    /// mailbox: nothing queued here is handed over or marked as taken.
    /// </summary>
    private void AppRmsTest(StationContext context)
    {
        if (Rms is null)
        {
            Send(context, "The RMS gateway is not running, so there is nothing to dial.");
            Send(context, "RMS needs WINLINKRMS switched on and this application switched on.");
            return;
        }

        if (context.Busy)
        {
            Send(context, "Still running the last request.");
            return;
        }

        context.Busy = true;
        Send(context, $"Dialling {Rms.Callsign} over loopback as {context.Callsign} ...");
        Send(context, "Temporary mailbox: no real mail is sent or taken by this test.");

        _ = SendRmsTestAsync(context);
    }

    private async Task SendRmsTestAsync(StationContext context)
    {
        try
        {
            var report = await RmsSelfTest.RunAsync(Rms!.Callsign, context.Callsign)
                .ConfigureAwait(false);

            // The transcript is a corpus file body: the same text, saved, can be
            // replayed by the tests to pin the exact bytes this session used.
            foreach (string line in report.Transcript.TrimEnd('\n')
                         .Replace("\r\n", "\n").Split('\n'))
                Send(context, line.TrimEnd('\r'));

            foreach (string failure in report.Failures) Send(context, $"  {failure}");

            Send(context, report.Passed
                ? "Result: PASS. Login answered, one message collected, one accepted, FQ."
                : "Result: FAIL. The gateway did not complete the session; see above.");
        }
        catch (Exception ex)
        {
            Send(context, $"The self-test could not run: {ex.Message}");
        }
        finally
        {
            context.Busy = false;
            SendPrompt(context);
        }
    }

    // ------------------------------------------------------------------ pages

    private void SendInfoPage(StationContext context)
    {
        Send(context, $"{_runtime.Identity.NodeCall}" +
                      (_runtime.Identity.NodeAlias.Length > 0 ? $" ({_runtime.Identity.NodeAlias})" : ""));

        string? text = InfoText?.Invoke();

        if (!string.IsNullOrWhiteSpace(text))
        {
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
                Send(context, line.TrimEnd());
        }
        else
        {
            Send(context, "No information page has been written for this node.");
        }

        Send(context, $"Ports: {_runtime.Ports.Count(p => p.IsActive)} up, " +
                      $"stations: {_runtime.Users.Count}, " +
                      $"uptime: {FormatUptime(_runtime.Stats.Uptime)}.");

        var apps = _config().Applications.OrderBy(a => a.ApplNum).ToList();
        if (apps.Count > 0)
        {
            Send(context, "Applications:");
            foreach (var app in apps)
            {
                Send(context, $"  {app.Alias,-8} {app.Callsign}" +
                              (app.AnswersOnSsid ? "" : "  (node command only)"));
            }
        }
    }

    private void SendWhoPage(StationContext context)
    {
        var users = _runtime.Users;
        var console = ConsoleStations();

        if (users.Count == 0 && console.Count == 0)
        {
            Send(context, "Nobody else is connected.");
            return;
        }

        Send(context, "Callsign     Port    Mode      Connected");
        foreach (var user in users)
        {
            Send(context, $"{user.Call,-12} {user.Port,-7} {user.Mode,-9} {user.ConnectedAt.LocalDateTime:HH:mm:ss}");
        }

        // Console callers have a callsign and a port, but no AX.25 session, so
        // NodeRuntime cannot list them. Leaving them out would tell a station
        // nobody is here while somebody is sitting at the prompt.
        foreach (var station in console)
        {
            Send(context, $"{station.Callsign,-12} {"telnet",-7} {"console",-9} " +
                          $"{station.ConnectedAt.LocalDateTime:HH:mm:ss}");
        }
    }

    private void SendHeardPage(StationContext context, string? portFilter)
    {
        var entries = _runtime.Mheard.Entries;

        if (portFilter is not null && int.TryParse(portFilter, out int portNum))
            entries = _runtime.Mheard.ForPort(portNum).ToList();

        if (entries.Count == 0)
        {
            Send(context, "Nothing heard yet.");
            return;
        }

        Send(context, "Callsign     Port  Heard     Frames");
        foreach (var heard in entries.Take(25))
        {
            Send(context, $"{heard.Call,-12} {heard.Port,-5} " +
                          $"{heard.LastHeard.LocalDateTime:HH:mm:ss}  {heard.FrameCount}");
        }
    }

    private void SendSysopPage(StationContext context)
    {
        var stats = _runtime.Stats;

        Send(context, $"Uptime    : {FormatUptime(stats.Uptime)}");
        Send(context, $"Ports     : {_runtime.Ports.Count(p => p.IsActive)} of {_runtime.Ports.Count} up");
        Send(context, $"Stations  : {_runtime.Users.Count + ConsoleStations().Count}");
        Send(context, $"Links     : {_runtime.Links.Count}");
        Send(context, $"Frames TX : {stats.TotalFramesTx}");
        Send(context, $"Frames RX : {stats.TotalFramesRx}");
        Send(context, $"Mailbox   : {(Bbs is null ? "not running" : "running")}");
        Send(context, context.IsSysop
            ? "You are recognised as sysop; the node commands are yours (type BYE, then ? for them)."
            : "Messages for the sysop can be left in the mailbox addressed to SYSOP.");
    }

    /// <summary>
    /// Bulletins without entering the mailbox: a station that wants the news
    /// should not have to learn mail commands to read it.
    /// </summary>
    private void AppNetlog(StationContext context, string[] parts)
    {
        if (Bbs is null)
        {
            Send(context, "The mailbox is not running, so there are no bulletins here.");
            return;
        }

        string command = parts.Length > 0 ? parts[0].ToUpperInvariant() : "L";

        var bulletins = Bbs.BulletinsFor(context.Callsign);

        if (command == "R" && parts.Length > 1 && int.TryParse(parts[1], out int number))
        {
            var bulletin = bulletins.FirstOrDefault(m => m.Number == number);

            if (bulletin is null)
            {
                Send(context, $"No bulletin {number}.");
                return;
            }

            Send(context, $"From: {bulletin.From}  To: {bulletin.ToSummary}  {bulletin.Date}");
            Send(context, $"Subject: {bulletin.Subject}");
            Send(context, "");
            foreach (var line in bulletin.Body.Replace("\r\n", "\n").Split('\n'))
                Send(context, line.TrimEnd());
            return;
        }

        if (command is "H" or "HELP" or "?")
        {
            Send(context, "NETLOG: L lists bulletins, R <number> reads one, BYE leaves.");
            return;
        }

        if (bulletins.Count == 0)
        {
            Send(context, "No bulletins.");
            return;
        }

        Send(context, "  Num  From         Date              Subject");
        foreach (var bulletin in bulletins)
        {
            Send(context, $"  {bulletin.Number,3}  {bulletin.From,-12} {bulletin.Date,-17} {bulletin.Subject}");
        }
    }

    /// <summary>
    /// One station to another, without a room. Text typed without a command
    /// goes to the station picked with TALK, so a conversation is just typing.
    /// </summary>
    private void AppTalk(StationContext context, string command, string trimmed, string[] parts)
    {
        if (command is "WHO" or "U" or "USERS")
        {
            SendWhoPage(context);
            return;
        }

        if (command is "TALK" or "T")
        {
            if (parts.Length < 2)
            {
                Send(context, context.TalkPartner is null
                    ? "Usage: TALK <callsign>"
                    : $"You are talking to {context.TalkPartner}. TALK <callsign> changes it.");
                return;
            }

            string target = parts[1].ToUpperInvariant();

            if (target.Equals(context.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                Send(context, "You cannot talk to yourself.");
                return;
            }

            if (FindContext(target) is null)
            {
                Send(context, $"{target} is not connected to this node.");
                return;
            }

            context.TalkPartner = target;
            Send(context, $"Talking to {target}. Type your message, or BYE to leave.");
            return;
        }

        if (context.TalkPartner is null)
        {
            Send(context, "Pick who you are talking to first: TALK <callsign>.");
            return;
        }

        var partner = FindContext(context.TalkPartner);

        if (partner is null)
        {
            Send(context, $"{context.TalkPartner} has left the node. TALK <callsign> picks someone else.");
            context.TalkPartner = null;
            return;
        }

        WriteTo(partner, $"\r*** TALK {context.Callsign}: {trimmed}\r");

        // A station sitting at the node prompt needs its prompt back after the
        // interruption, or it looks like the node has stopped listening.
        if (partner.Mode == StationMode.Node) SendPrompt(partner);
    }
}
