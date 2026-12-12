namespace QSPacket.Core.Shell;

/// <summary>What a palette entry does when it is chosen.</summary>
public enum PaletteKind
{
    /// <summary>Opens a screen: a table, Setup, the mailbox.</summary>
    Screen,

    /// <summary>A node command that needs nothing more.</summary>
    Command,

    /// <summary>A node command that needs an answer: typing it alone would be half a command.</summary>
    Answer,
}

/// <summary>
/// One entry in the command palette.
/// <para>
/// A screen carries a key the window understands (<c>table:3</c>, <c>setup</c>).
/// A command carries the text the console would send. An answer carries the
/// prefix only, so choosing it fills the command box and stops: running
/// <c>C</c> with no call sign would be a question the node cannot answer.
/// </para>
/// </summary>
public sealed record PaletteItem(string Title, string Detail, PaletteKind Kind, string Key = "")
{
    public static PaletteItem Screen(string title, string detail, string key) =>
        new(title, detail, PaletteKind.Screen, key);

    public static PaletteItem Command(string title, string detail, string text) =>
        new(title, detail, PaletteKind.Command, text);

    public static PaletteItem Answer(string title, string detail, string prefix) =>
        new(title, detail, PaletteKind.Answer, prefix);

    /// <summary>
    /// One Setup field, reached by its tab and its directive, so the palette can
    /// open Setup on the right page and put the cursor in the field. The list is
    /// built by the window from Setup's own catalogue, so the two cannot drift.
    /// </summary>
    public static PaletteItem Setting(string label, string tab, string directive) =>
        new(label, $"Setup · {tab} · {directive}", PaletteKind.Screen, $"setup:{tab}:{directive}");
}

/// <summary>
/// The screens and node commands the palette offers, and the rule that decides
/// which of them match what the sysop has typed.
/// <para>
/// The command list is the node's own help list, not a second one invented
/// here, so a command that the node does not answer to cannot be offered.
/// </para>
/// </summary>
public static class CommandPalette
{
    /// <summary>
    /// Every entry is reachable with an empty box, so a sysop who does not know
    /// the name can scroll the whole list. The window scrolls it; 60 is past
    /// today's catalogue with room for the screens still to come.
    /// </summary>
    public const int MaxResults = 60;

    public static IReadOnlyList<PaletteItem> Catalogue { get; } = Build();

    private static List<PaletteItem> Build() =>
    [
        PaletteItem.Screen("Console", "Type a node command", "console"),
        PaletteItem.Screen("Dashboard", "Ports, stations, mail, traffic and faults in one place", "table:7"),
        PaletteItem.Screen("Network", "Nodes, routes, links, heard stations, users, warnings and traffic", "network"),
        PaletteItem.Screen("Traffic monitor", "Live trace of every frame on every port", "table:6"),
        PaletteItem.Screen("Nodes table", "Stations this node can reach", "table:0"),
        PaletteItem.Screen("Routes table", "Routes learned by NET/ROM", "table:1"),
        PaletteItem.Screen("Links table", "Stations connected now", "table:2"),
        PaletteItem.Screen("Heard table", "Stations heard, with signal and age", "table:3"),
        PaletteItem.Screen("Users table", "Callers using the node", "table:4"),
        PaletteItem.Screen("Warnings table", "Configuration and runtime warnings", "table:5"),
        PaletteItem.Screen("Setup", "Change the configuration", "setup"),
        PaletteItem.Screen("Setup: Station", "Call sign, alias, locator and sysop password", "setup:station"),
        PaletteItem.Screen("Setup: Start", "Starting points: replace everything or add to what I have", "setup:start"),
        PaletteItem.Screen("Setup: Ports", "Radio and network ports, and their timing", "setup:ports"),
        PaletteItem.Screen("Setup: Beacons", "Beacon text and interval for each port", "setup:beacons"),
        PaletteItem.Screen("Setup: Network", "APRS, Winlink and ARDOP, NET/ROM, and diagnostics", "setup:network"),
        PaletteItem.Screen("Setup: Callsigns", "Who may use which port, and the licence database", "setup:callsigns"),
        PaletteItem.Screen("Setup: Models", "The assistant switch and the model file", "setup:models"),
        PaletteItem.Screen("Setup: Theme", "The palette's colours and the text size", "setup:theme"),
        PaletteItem.Screen("Setup wizard", "Configure a new node from nothing", "wizard"),
        PaletteItem.Screen("Applications", "Switch the BBS, chat and other applications on or off", "applications"),
        PaletteItem.Screen("Mailbox", "Read, write and kill messages", "mailbox"),
        PaletteItem.Screen("White pages", "Users this node knows, with notes and limits: the BBS command WP", "users"),
        PaletteItem.Screen("Log", "Read qspacket.log, filtered by severity, category or text", "log"),
        PaletteItem.Screen("Forwarding queue", "Mail waiting for each peer, and why it waits", "forwarding"),
        PaletteItem.Screen("NET/ROM topology", "Routes, their next hops and how long each has left", "topology"),
        PaletteItem.Screen("Map", "Stations with a locator, their distance and bearing", "map"),
        PaletteItem.Screen("Statistics", "Frames, stations and messages for each day", "statistics"),
        PaletteItem.Screen("Status page", "The read-only web page, if a port is set", "webpage"),
        PaletteItem.Screen("About", "This build, its licence and the people who made it", "about"),

        PaletteItem.Command("INFO", "Node information", "I"),
        PaletteItem.Command("NODES", "List NET/ROM nodes", "N"),
        PaletteItem.Command("ROUTES", "List routes", "R"),
        PaletteItem.Command("PORTS", "List ports", "P"),
        PaletteItem.Command("MHEARD", "Stations recently heard", "MH"),
        PaletteItem.Command("LINKS", "Connected links", "L"),
        PaletteItem.Command("USERS", "Stations using the node", "U"),
        PaletteItem.Command("STATUS", "Node status", "S"),
        PaletteItem.Command("BBS", "Open the BBS, if one is configured", "B"),
        PaletteItem.Command("CHAT", "Join the chat room, if one is configured", "CHAT"),
        PaletteItem.Command("CMSTEST", "Test the Winlink CMS login without sending mail", "CMSTEST"),
        PaletteItem.Command("PASSWORD", "Identify as sysop", "PASSWORD"),
        PaletteItem.Command("CONFIRM", "Confirm the assistant's action", "CONFIRM"),
        PaletteItem.Command("FWDLIST", "List forwarding peers", "FWDLIST"),

        PaletteItem.Answer("CONNECT…", "Connect to another station: C <call>", "C "),
        PaletteItem.Answer("LOOKUP…", "Licence class and location: LOOKUP <call>", "LOOKUP "),
        PaletteItem.Answer("LICCHECK…", "Whether a call may use a port: LICCHECK <call> <port>", "LICCHECK "),
        PaletteItem.Answer("FWD…", "Forward pending mail to a peer: FWD <call>", "FWD "),
        PaletteItem.Answer("HFCALL…", "Winlink exchange over ARDOP: HFCALL <call>", "HFCALL "),
        PaletteItem.Answer("ASK…", "Plain-English assistant: ASK <text>", "ASK "),
        PaletteItem.Answer("MHEARD…", "Stations heard on one port: MH <port>", "MH "),
    ];

    /// <summary>
    /// The entries that match <paramref name="query"/>, best first.
    /// <para>
    /// A title that starts with the text comes before one that merely contains
    /// it, and the detail is searched last: a sysop typing <c>port</c> means the
    /// PORTS command, not every sentence with the word in it.
    /// </para>
    /// </summary>
    public static IReadOnlyList<PaletteItem> Filter(string? query, IReadOnlyList<PaletteItem>? items = null)
    {
        items ??= Catalogue;

        string text = (query ?? string.Empty).Trim();

        if (text.Length == 0)
            return items.Take(MaxResults).ToList();

        var ranked = new List<(PaletteItem Item, int Rank, int Order)>();

        for (int i = 0; i < items.Count; i++)
        {
            PaletteItem item = items[i];

            int rank = Rank(item, text);
            if (rank < 0) continue;

            ranked.Add((item, rank, i));
        }

        return ranked
            .OrderBy(r => r.Rank)
            .ThenBy(r => r.Order)
            .Take(MaxResults)
            .Select(r => r.Item)
            .ToList();
    }

    private static int Rank(PaletteItem item, string text)
    {
        if (item.Title.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return 0;

        if (item.Key.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return 1;

        // A word inside the title, so "table" finds "Nodes table".
        if (item.Title.Contains(text, StringComparison.OrdinalIgnoreCase)) return 2;

        if (item.Key.Contains(text, StringComparison.OrdinalIgnoreCase)) return 3;

        if (item.Detail.Contains(text, StringComparison.OrdinalIgnoreCase)) return 4;

        return -1;
    }
}
