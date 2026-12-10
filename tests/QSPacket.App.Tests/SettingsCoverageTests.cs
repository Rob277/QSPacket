using System.Collections;
using System.Reflection;
using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The requirement is that the whole program can be set up from the menus. A
/// directive the parser knows but no window offers is a setting only a text
/// editor can reach, so the test compares the parser's own handler tables with
/// the settings the windows offer.
/// <para>
/// The map comes from the parser, not a second list: a directive added to a
/// handler table appears here without anyone remembering to add it.
/// </para>
/// </summary>
public class SettingsCoverageTests
{
    /// <summary>
    /// Directives that are handled but deliberately have no control. Each one
    /// needs a reason, so the list cannot grow into a way to silence the test.
    /// </summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PORTNUM"] = "The port number is chosen by Add and shown in the port list, not typed.",
        ["PROTOCOL"] = "Protocol is chosen with the port kind, which writes the right value.",
        ["BAUDRATE"] = "An old spelling of SPEED; the editor writes SPEED.",
        ["MAXFRAME"] = "Shown in the port editor's advanced block; the catalogue row is not written yet.",
        ["TXTAIL"] = "Shown in the port editor's advanced block; the catalogue row is not written yet.",
        ["FULLDUP"] = "Shown in the port editor's advanced block; the catalogue row is not written yet.",
        ["TYPE"] = "The port type is chosen with the kind, which writes this value.",
        ["INTERNETGATEWAY"] = "Removed compatibility directive: it only carries a warning for an old file.",
    };

    /// <summary>
    /// Directives with a control in another window, reached from the menus. The
    /// value is the menu path, so the test says where a sysop finds it.
    /// </summary>
    private static readonly Dictionary<string, string> WindowCovered = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AREAEXPIRY"] = "Mailbox window: the housekeeping panel",
        ["MAILEXPIRY"] = "Mailbox window: the housekeeping panel",
        ["FORWARDINTERVAL"] = "Applications window: the BBS settings",
        ["FORWARD"] = "Applications window: the forwarding peers",
    };

    [Fact]
    public void Every_parser_directive_has_a_way_in()
    {
        var covered = SetupMenuViewModel.Catalogue
            .Select(hit => hit.Directive)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = Directives()
            .Where(directive => !covered.Contains(directive) &&
                                !Allowed.ContainsKey(directive) &&
                                !WindowCovered.ContainsKey(directive))
            .OrderBy(directive => directive, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These directives have no settings page, no application page and no allow-list entry:" +
            Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Every_allow_list_entry_still_needs_its_reason()
    {
        Assert.All(Allowed, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value)));
        Assert.All(WindowCovered, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value)));
    }

    /// <summary>Every directive in the parser's global and port handler tables.</summary>
    private static List<string> Directives()
    {
        var directives = new List<string>();

        foreach (string field in new[] { "GlobalHandlers", "PortHandlers", "PortAccessHandlers" })
        {
            var map = typeof(ConfigParser)
                .GetField(field, BindingFlags.NonPublic | BindingFlags.Static)?
                .GetValue(null) as IDictionary;

            if (map is null) continue;

            foreach (object key in map.Keys)
                if (key is string directive) directives.Add(directive);
        }

        return directives.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
