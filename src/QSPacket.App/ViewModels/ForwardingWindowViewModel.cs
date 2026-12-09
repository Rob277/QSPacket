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

    [ObservableProperty] private string _editInterval = "";

    [ObservableProperty] private string _editWindowStart = "";

    [ObservableProperty] private string _editWindowEnd = "";

    [ObservableProperty] private string _editRetryLimit = "";

    /// <summary>What is wrong with the schedule in the box, one line each.</summary>
    [ObservableProperty] private string _editProblems = "";

    partial void OnSelectedChanged(ForwardingPeer? value) => FillSchedule();

    private void FillSchedule()
    {
        EditProblems = "";

        if (Selected is null)
        {
            EditInterval = EditWindowStart = EditWindowEnd = EditRetryLimit = "";
            return;
        }

        ForwardPolicy policy = _controls.PolicyFor(Selected.Callsign);
        EditInterval = policy.IntervalMinutes.ToString();
        EditWindowStart = policy.WindowStartHour.ToString();
        EditWindowEnd = policy.WindowEndHour.ToString();
        EditRetryLimit = policy.RetryLimit.ToString();
    }

    [RelayCommand]
    private void ForwardNow()
    {
        if (Selected is null) return;

        // The answer describes the action, so it is set after the refresh that
        // would otherwise replace it with the reading's own sentence.
        string answer = _controls.AskNow(Selected.Callsign);
        Refresh();
        Status = answer;
    }

    [RelayCommand]
    private void Retry()
    {
        if (Selected is null) return;

        string answer = _controls.Retry(Selected.Callsign);
        Refresh();
        Status = answer;
    }

    [RelayCommand]
    private void Hold()
    {
        if (Selected is null) return;

        string answer = _controls.SetHeld(Selected.Callsign, true);
        Refresh();
        Status = answer;
    }

    [RelayCommand]
    private void Release()
    {
        if (Selected is null) return;

        string answer = _controls.SetHeld(Selected.Callsign, false);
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

        var problems = ForwardPolicies.Validate(EditInterval, EditWindowStart, EditWindowEnd, EditRetryLimit).ToList();
        if (problems.Count > 0)
        {
            EditProblems = string.Join("\n", problems);
            return;
        }

        var policy = ForwardPolicies.FromText(EditInterval, EditWindowStart, EditWindowEnd, EditRetryLimit);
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
