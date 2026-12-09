using QSPacket.Core.Bbs;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The actions the forwarding window may take, as one seam.
/// <para>
/// It is an interface rather than a set of delegates so the window can be
/// tested with a recorder and so every action has one place that decides what
/// it means. Nothing here sends: the actions change what the next cycle will do.
/// </para>
/// </summary>
public interface IForwardingControls
{
    /// <summary>The policy a peer is using now, from the working config.</summary>
    ForwardPolicy PolicyFor(string callsign);

    /// <summary>Makes the peer due at the next cycle, if it is not held or stuck.</summary>
    string AskNow(string callsign);

    /// <summary>Clears the failures and the hold. Does not send anything.</summary>
    string Retry(string callsign);

    /// <summary>Holds or releases the peer. Returns the sentence to show.</summary>
    string SetHeld(string callsign, bool held);

    /// <summary>
    /// Saves an edited schedule for one peer. Returns the problems when the
    /// text is not usable, or an empty list when it was saved. Asynchronous
    /// because it writes the config, and a blocking wait on the UI thread
    /// would freeze the window.
    /// </summary>
    Task<IReadOnlyList<string>> SaveScheduleAsync(string callsign, ForwardPolicy policy);
}

/// <summary>
/// A window with no node behind it: every action answers in words and changes
/// nothing. Used by the design preview and by tests of the window's wiring.
/// </summary>
public sealed class InertForwardingControls : IForwardingControls
{
    public ForwardPolicy PolicyFor(string callsign) => ForwardPolicies.Default;

    public string AskNow(string callsign) => "Nothing is connected to a node, so nothing was asked for.";

    public string Retry(string callsign) => "Nothing is connected to a node, so nothing was cleared.";

    public string SetHeld(string callsign, bool held) => "Nothing is connected to a node, so nothing was held.";

    public Task<IReadOnlyList<string>> SaveScheduleAsync(string callsign, ForwardPolicy policy) =>
        Task.FromResult<IReadOnlyList<string>>(["Nothing is connected to a node, so the schedule was not saved."]);
}
