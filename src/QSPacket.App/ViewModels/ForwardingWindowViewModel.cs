using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Bbs;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The forwarding window: one block per peer, refreshed from whatever the
/// caller can see.
/// <para>
/// The provider is passed in rather than reached for, so the window can be
/// tested with a fixed report and no node, and so a slow reading can never
/// happen on a background thread the caller does not control.
/// </para>
/// </summary>
public sealed partial class ForwardingWindowViewModel : ObservableObject
{
    private readonly Func<ForwardingReport> _provider;
    private readonly IForwardingControls _controls;

    public ForwardingWindowViewModel(Func<ForwardingReport> provider, IForwardingControls? controls = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _controls = controls ?? new InertForwardingControls();
        Refresh();
    }

    // ------------------------------------------------------------- controls

    /// <summary>The peer whose schedule is being edited, chosen from the list.</summary>
    [ObservableProperty] private ForwardingPeer? _selected;

    [ObservableProperty] private int _editIntervalMinutes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowLabel))]
    private int _editWindowStartHour;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowLabel))]
    private int _editWindowEndHour;

    [ObservableProperty] private int _editRetryLimit;

    /// <summary>"Window 08 → 22 UTC": the two hours, as one phrase.</summary>
    public string WindowLabel => $"Window {EditWindowStartHour:00} → {EditWindowEndHour:00} UTC";

    /// <summary>What is wrong with the schedule in the box, one line each.</summary>
    [ObservableProperty] private string _editProblems = "";

    partial void OnSelectedChanged(ForwardingPeer? value) => FillSchedule();

    private void FillSchedule()
    {
        EditProblems = "";

        if (Selected is null)
        {
            EditIntervalMinutes = 0;
            EditWindowStartHour = 0;
            EditWindowEndHour = 0;
            EditRetryLimit = 0;
            return;
        }

        ForwardPolicy policy = _controls.PolicyFor(Selected.Callsign);
        EditIntervalMinutes = policy.IntervalMinutes;
        EditWindowStartHour = policy.WindowStartHour;
        EditWindowEndHour = policy.WindowEndHour;
        EditRetryLimit = policy.RetryLimit;
    }

    // ------------------------------------------------------ one peer's actions

    [RelayCommand]
    private void ForwardPeerNow(ForwardingPeer? peer) =>
        Act(peer, row => _controls.AskNow(row.Callsign));

    [RelayCommand]
    private void RetryPeer(ForwardingPeer? peer) =>
        Act(peer, row => _controls.Retry(row.Callsign));

    [RelayCommand]
    private void ToggleHoldPeer(ForwardingPeer? peer) =>
        Act(peer, row => _controls.SetHeld(row.Callsign, !row.Held));

    /// <summary>
    /// Runs one action on the peer whose card holds the button, never on the
    /// peer chosen for the schedule: a card must not act on its neighbour.
    /// </summary>
    private void Act(ForwardingPeer? peer, Func<ForwardingPeer, string> action)
    {
        if (peer is null) return;

        // The answer describes the action, so it is set after the refresh that
        // would otherwise replace it with the reading's own sentence.
        string answer = action(peer);
        Refresh();
        Status = answer;
    }

    [RelayCommand]
    private async Task SaveScheduleAsync()
    {
        if (Selected is null)
        {
            EditProblems = "Choose a peer first.";
            return;
        }

        var problems = new List<string>();

        if (EditIntervalMinutes is < 0 or > ForwardPolicies.MaxIntervalMinutes)
            problems.Add($"Interval: use 0 to {ForwardPolicies.MaxIntervalMinutes} minutes.");
        if (EditWindowStartHour is < 0 or > 23)
            problems.Add("Window start: use an hour from 0 to 23.");
        if (EditWindowEndHour is < 0 or > 23)
            problems.Add("Window end: use an hour from 0 to 23.");
        if (EditRetryLimit is < 1 or > ForwardPolicies.MaxRetryLimit)
            problems.Add($"Retry limit: use 1 to {ForwardPolicies.MaxRetryLimit} tries.");

        if (problems.Count > 0)
        {
            EditProblems = string.Join("\n", problems);
            return;
        }

        var policy = new ForwardPolicy(
            EditIntervalMinutes, EditWindowStartHour, EditWindowEndHour, EditRetryLimit);
        var refused = await _controls.SaveScheduleAsync(Selected.Callsign, policy);

        if (refused is { Count: > 0 })
        {
            EditProblems = string.Join("\n", refused);
            return;
        }

        EditProblems = "";
        string call = Selected.Callsign;

        string saved = $"Schedule saved for {call}: every {policy.IntervalMinutes} min, " +
                       $"window {ForwardPolicies.DescribeWindow(policy.WindowStartHour, policy.WindowEndHour)}, " +
                       $"{policy.RetryLimit} tries.";
        Refresh();
        Status = saved;
    }

    public ObservableCollection<ForwardingPeer> Peers { get; } = [];

    [ObservableProperty] private string _summaryLine = "";

    [ObservableProperty] private string _summarySecondLine = "";

    [ObservableProperty] private string _status = "";

    [ObservableProperty] private string _updatedAt = "never";

    /// <summary>Reads the state again. Safe to call from a test.</summary>
    public void Refresh()
    {
        ForwardingReport report;

        try
        {
            report = _provider();
        }
        catch (Exception ex)
        {
            // A reading that fails must say so in this window: a blank list
            // would look like a node with nothing to send.
            Status = $"Could not read the forwarding state: {ex.Message}";
            return;
        }

        SummaryLine = report.Summary.Line;
        SummarySecondLine = report.Summary.SecondLine;

        string? chosen = Selected?.Callsign;

        Peers.Clear();
        foreach (ForwardingPeer peer in report.Peers) Peers.Add(peer);

        // Keep the sysop's choice across a refresh: a list rebuilt every second
        // that drops the selection would make the buttons unusable.
        Selected = chosen is null
            ? null
            : Peers.FirstOrDefault(p => string.Equals(p.Callsign, chosen, StringComparison.OrdinalIgnoreCase));

        UpdatedAt = DateTimeOffset.Now.ToString("HH:mm:ss");
        Status = report.Peers.Count == 0
            ? report.Summary.Line
            : $"{report.Peers.Count} {(report.Peers.Count == 1 ? "peer" : "peers")} listed. " +
              "Nothing here sends or changes anything.";
    }
}
