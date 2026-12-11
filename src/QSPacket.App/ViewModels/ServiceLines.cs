using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// One gateway service, as the Dashboard's Services line states it.
/// <para>
/// The word and the marker come from the state the service already reports.
/// Nothing here polls, waits or checks a health endpoint: a service that says
/// nothing is Off, not "unknown".
/// </para>
/// </summary>
public sealed record ServiceLine(
    string Name,
    string StateWord,
    LampState Lamp,
    string Sentence,
    string ActionKey)
{
    /// <summary>True when the service asked for itself and is not on the air.</summary>
    public bool IsFault => Lamp == LampState.Fault;

    /// <summary>A fault carries one way to the settings that cause it.</summary>
    public bool HasAction => IsFault && ActionKey.Length > 0;

    public string ActionLabel => HasAction ? "Open Setup" : "";
}

/// <summary>What the service line needs to know. Both halves are optional.</summary>
public sealed record ServiceReadings(
    bool RmsConfigured,
    string RmsState,
    bool HfConfigured,
    string HfState);

/// <summary>
/// The gateway services the node can run, built from the states the host
/// already reports.
/// <para>
/// Only a service that is in the configuration is listed. A service that is
/// configured and switched off says Off; a node with no Winlink settings at
/// all has no Services line, because an empty row of "Off" is noise.
/// </para>
/// </summary>
public static class ServiceLines
{
    /// <summary>Where the Winlink and ARDOP settings live in Setup.</summary>
    public const string SetupSection = "setup:Network";

    public static IReadOnlyList<ServiceLine> Build(ServiceReadings readings)
    {
        var lines = new List<ServiceLine>(2);

        if (readings.RmsConfigured) lines.Add(Line("Winlink RMS", readings.RmsState));
        if (readings.HfConfigured) lines.Add(Line("Winlink HF (ARDOP)", readings.HfState));

        return lines;
    }

    private static ServiceLine Line(string name, string state)
    {
        string text = (state ?? "").Trim();
        string lower = text.ToLowerInvariant();

        // "Offline" is the gateway's own word for a modem it has given up on:
        // it was asked for and is not there, which is a fault, not a choice.
        if (lower.StartsWith("failed", StringComparison.Ordinal)
            || lower.StartsWith("offline", StringComparison.Ordinal))
        {
            return new ServiceLine(name, "Failed", LampState.Fault, text, SetupSection);
        }

        if (lower.StartsWith("running", StringComparison.Ordinal))
            return new ServiceLine(name, "On", LampState.Up, "", "");

        if (lower.StartsWith("start", StringComparison.Ordinal))
            return new ServiceLine(name, "Starting", LampState.Off, "", "");

        return new ServiceLine(name, "Off", LampState.Off, "", "");
    }
}
