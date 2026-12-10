using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Packet.Fbb;
using QSPacket.Core.Bbs;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The mailbox window: read what the board holds, find one message among many,
/// kill a message, write a new one, and decide how long mail is kept — without
/// knowing the command line.
/// <para>
/// This is the sysop's view, so it shows private mail addressed to other
/// stations as well as bulletins. It edits the same store the BBS command and
/// the forwarding code use, so a message killed here is gone for everyone.
/// </para>
/// </summary>
public sealed partial class BbsWindowViewModel : ObservableObject
{
    private readonly BbsStore _store;
    private readonly string _boardCall;
    private readonly Func<MailHousekeepingSettings, Task>? _saveSettings;
    private readonly Func<string, bool>? _isPeerHeld;
    private readonly Func<BbsMessage, bool>? _isOwed;
    // Two counts, because the line above the list names both: what matches the
    // search and what the mailbox holds in total.
    private int _matched;
    private int _total;

    public BbsWindowViewModel(
        BbsStore store,
        string boardCall,
        MailHousekeepingSettings? settings = null,
        Func<MailHousekeepingSettings, Task>? saveSettings = null,
        Func<string, bool>? isPeerHeld = null,
        Func<BbsMessage, bool>? isOwed = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _boardCall = boardCall.Trim().ToUpperInvariant();
        Settings = settings ?? new MailHousekeepingSettings();
        _saveSettings = saveSettings;
        _isPeerHeld = isPeerHeld;
        _isOwed = isOwed;

        Refresh();
    }

    /// <summary>One row per message that matches the search, newest first.</summary>
    public ObservableCollection<BbsMessageRow> Messages { get; } = [];

    [ObservableProperty] private BbsMessageRow? _selectedMessage;

    /// <summary>The body of the message being read, with line endings the screen understands.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBody))]
    private string _body = "";

    /// <summary>False when no message is chosen, so the reader can say so.</summary>
    public bool HasBody => Body.Length > 0;

    [ObservableProperty] private string _status = "";

    /// <summary>Set while the compose fields are open.</summary>
    [ObservableProperty] private bool _isComposing;

    [ObservableProperty] private string _composeTo = "";
    [ObservableProperty] private string _composeSubject = "";
    [ObservableProperty] private string _composeBody = "";

    /// <summary>The board's own callsign, so the window says whose mail this is.</summary>
    public string BoardCall => _boardCall;

    // -------------------------------------------------------------- the search

    /// <summary>The questions the one box can ask.</summary>
    public IReadOnlyList<string> SearchFields { get; } = ["Any", "From", "Subject", "Text"];

    [ObservableProperty] private string _searchField = "Any";

    [ObservableProperty] private string _search = "";

    partial void OnSearchFieldChanged(string value) => Refresh();

    partial void OnSearchChanged(string value) => Refresh();

    /// <summary>
    /// The one box, read as the chosen question. One field is filled, so the
    /// search rules in Core still decide every match.
    /// </summary>
    public MailQuery Query => SearchField switch
    {
        "From" => new MailQuery { Call = Search },
        "Subject" => new MailQuery { Subject = Search },
        "Text" => new MailQuery { Text = Search },
        _ => new MailQuery { Any = Search },
    };

    /// <summary>"showing 12 of 340", so a hidden message is never a surprise.</summary>
    public string CountText => MailSearch.CountLine(_matched, _total);

    public string EmptyText => MailSearch.EmptySentence(Query, _boardCall);

    public bool HasMessages => Messages.Count > 0;

    [RelayCommand]
    public void ClearSearch() => Search = "";

    // ---------------------------------------------------------- housekeeping

    public MailHousekeepingSettings Settings { get; }

    /// <summary>Asks the window before something irreversible. Null refuses.</summary>
    public Func<ConfirmRequest, Task<bool>>? ConfirmAsync { get; set; }

    [ObservableProperty] private bool _isHousekeepingOpen;

    /// <summary>The node-wide number as typed, so a half-typed value is not applied.</summary>
    [ObservableProperty] private string _expiryDaysText = "";

    [ObservableProperty] private string _planText = "";

    [ObservableProperty] private string _settingsError = "";

    public bool HasSettingsError => SettingsError.Length > 0;

    partial void OnSettingsErrorChanged(string value) => OnPropertyChanged(nameof(HasSettingsError));

    public ObservableCollection<AreaExpiryRow> Areas { get; } = [];

    [ObservableProperty] private AreaExpiryRow? _selectedArea;

    [ObservableProperty] private string _renameTo = "";

    [RelayCommand]
    public void ToggleHousekeeping()
    {
        IsHousekeepingOpen = !IsHousekeepingOpen;
        if (IsHousekeepingOpen) RefreshPlan();
    }

    /// <summary>Rebuilds what expiry would do. It changes nothing in the store.</summary>
    [RelayCommand]
    public void RefreshPlan()
    {
        ExpiryDaysText = Settings.Days.ToString();
        SettingsError = "";

        ExpiryPlan plan = BuildPlan();
        PlanText = plan.Summary;

        Areas.Clear();

        var counts = _store.VisibleToSysop()
            .Where(m => m.Type == B2MessageType.Bulletin && m.Area.Length > 0)
            .GroupBy(m => m.Area.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string area in _store.Areas) names.Add(area);
        foreach (string area in Settings.AreaDays.Keys) names.Add(area);

        foreach (string area in names)
        {
            Areas.Add(new AreaExpiryRow
            {
                Area = area,
                Count = counts.GetValueOrDefault(area),
                Days = Settings.AreaDays.TryGetValue(area, out int days) ? days : 0,
                DaysInput = (Settings.AreaDays.TryGetValue(area, out int input) ? input : 0).ToString(),
            });
        }

        SelectedArea = Areas.FirstOrDefault(a => a.Count > 0) ?? Areas.FirstOrDefault();
    }

    /// <summary>Saves the node-wide number. Zero means off, which is the default.</summary>
    [RelayCommand]
    public async Task ApplyDaysAsync()
    {
        if (!int.TryParse(ExpiryDaysText.Trim(), out int days))
        {
            SettingsError = "Days must be a whole number. Use 0 for off.";
            return;
        }

        var (ok, error) = MailHousekeeping.ValidateDays(days);
        if (!ok)
        {
            SettingsError = error!;
            return;
        }

        Settings.Days = days;
        SettingsError = "";
        await SaveSettingsAsync();
        RefreshPlan();

        Status = days == 0
            ? "Expiry is off. Nothing will be removed."
            : $"Mail older than {days} day(s) may be removed, after a confirmation.";
    }

    /// <summary>Sets or clears one area's own number.</summary>
    [RelayCommand]
    public async Task ApplyAreaDaysAsync(AreaExpiryRow? row)
    {
        row ??= SelectedArea;
        if (row is null) return;

        if (!int.TryParse(row.DaysInput.Trim(), out int days))
        {
            SettingsError = "Days must be a whole number. 0 follows the node number.";
            return;
        }

        var (ok, error) = MailHousekeeping.ValidateDays(days);
        if (!ok)
        {
            SettingsError = error!;
            return;
        }

        Settings.SetAreaDays(row.Area, days);
        SettingsError = "";
        await SaveSettingsAsync();
        RefreshPlan();

        Status = days == 0
            ? $"{row.Area} follows the node number."
            : $"{row.Area} is kept for {days} day(s).";
    }

    /// <summary>
    /// Renames an area on its bulletins. A rename, not a delete and re-post, so
    /// the numbers and read marks stay.
    /// </summary>
    [RelayCommand]
    public async Task RenameAreaAsync()
    {
        if (SelectedArea is not { } row)
        {
            Status = "Choose an area first.";
            return;
        }

        string to = RenameTo.Trim().ToUpperInvariant();

        var (ok, error) = MailHousekeeping.ValidateAreaName(to);
        if (!ok)
        {
            SettingsError = error!;
            return;
        }

        if (Areas.Any(a => !a.Area.Equals(row.Area, StringComparison.OrdinalIgnoreCase) &&
                           a.Area.Equals(to, StringComparison.OrdinalIgnoreCase)))
        {
            SettingsError = $"{to} already exists.";
            return;
        }

        int changed = await _store.RenameAreaAsync(row.Area, to);

        int days = Settings.AreaDays.TryGetValue(row.Area, out int kept) ? kept : 0;
        Settings.SetAreaDays(row.Area, 0);
        if (days > 0) Settings.SetAreaDays(to, days);

        await SaveSettingsAsync();
        SettingsError = "";
        RenameTo = "";
        Refresh();
        RefreshPlan();

        // After the refresh, which resets the line above the list.
        Status = changed == 0
            ? $"No bulletin carried the name {row.Area}."
            : $"{changed} bulletin(s) moved from {row.Area} to {to}.";
    }

    /// <summary>
    /// Removes an area's own number. A non-empty area is refused with a count,
    /// never cascaded: deleting a whole area's bulletins is not a side effect.
    /// </summary>
    [RelayCommand]
    public async Task RemoveAreaAsync()
    {
        if (SelectedArea is not { } row)
        {
            Status = "Choose an area first.";
            return;
        }

        if (row.Count > 0)
        {
            SettingsError = $"{row.Area} still holds {row.Count} bulletin(s). Kill them first, or rename the area.";
            return;
        }

        Settings.SetAreaDays(row.Area, 0);
        await SaveSettingsAsync();
        SettingsError = "";
        Status = $"{row.Area} removed from the list.";
        RefreshPlan();
    }

    /// <summary>
    /// Deletes exactly what the plan counted, and only after the sysop agrees to
    /// the number. With no confirm seam, or no plan, nothing is deleted.
    /// </summary>
    [RelayCommand]
    public async Task ExpireNowAsync()
    {
        ExpiryPlan plan = BuildPlan();

        if (plan.IsOff)
        {
            Status = "Expiry is off. Set a number of days first.";
            return;
        }

        if (plan.Expire.Count == 0)
        {
            Status = "Nothing to remove.";
            RefreshPlan();
            return;
        }

        if (ConfirmAsync is null)
        {
            Status = $"Nothing removed: {plan.Expire.Count} message(s) would go, and the window did not ask.";
            return;
        }

        bool agreed = await ConfirmAsync(new ConfirmRequest
        {
            Title = "Remove old mail?",
            Message = plan.ConfirmQuestion,
            ConfirmLabel = "Delete",
        });

        if (!agreed)
        {
            Status = "Nothing removed.";
            return;
        }

        int removed = await _store.RemoveMessagesAsync(plan.Expire.Select(m => m.Number));

        Refresh();
        RefreshPlan();

        // After the refresh, which resets the line above the list.
        Status = $"Removed {removed} message(s).";
    }

    private ExpiryPlan BuildPlan() =>
        MailHousekeeping.Plan(
            _store.VisibleToSysop(),
            DateTimeOffset.Now,
            message => Settings.DaysFor(message.Type == B2MessageType.Bulletin ? message.Area : ""),
            message => _isPeerHeld is not null && PeerOf(message) is { Length: > 0 } peer && _isPeerHeld(peer),
            // A bulletin has no peer to be held; it is judged by its area's
            // days, so it is only spared here when the seam is absent.
            message => _isPeerHeld is not null
                && message.Type != B2MessageType.Bulletin
                && PeerOf(message).Length == 0,
            // The send queue's own answer, so the count above matches what will
            // really be offered for forwarding.
            _isOwed);

    /// <summary>The station this message still belongs to, or empty for a bulletin.</summary>
    private static string PeerOf(BbsMessage message) =>
        message.Type == B2MessageType.Bulletin
            ? ""
            : message.To.FirstOrDefault()?.Trim() ?? "";

    private async Task SaveSettingsAsync()
    {
        if (_saveSettings is not null) await _saveSettings(Settings.Copy());
    }

    // --------------------------------------------------------------- the list

    partial void OnSelectedMessageChanged(BbsMessageRow? value)
    {
        if (value is null)
        {
            Body = "";
            return;
        }

        Body = _store.Find(value.Number)?.Body.Replace("\r\n", "\n").Replace('\r', '\n') ?? "";
    }

    /// <summary>Reads the store again, so a message that arrived on air shows up.</summary>
    [RelayCommand]
    public void Refresh()
    {
        int? keep = SelectedMessage?.Number;
        MailQuery query = Query;

        var all = _store.VisibleToSysop();
        var matching = all.Where(m => MailSearch.Matches(m, query)).ToList();

        _matched = matching.Count;
        _total = all.Count;

        Messages.Clear();

        foreach (var message in matching)
            Messages.Add(BbsMessageRow.Create(message, _boardCall));

        SelectedMessage = keep is { } number
            ? Messages.FirstOrDefault(row => row.Number == number)
            : Messages.FirstOrDefault();

        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(HasMessages));

        Status = query.IsEmpty
            ? (all.Count == 0 ? $"No messages held at {_boardCall}." : $"{all.Count} message(s) at {_boardCall}.")
            : $"{matching.Count} of {all.Count} message(s) match.";
    }

    /// <summary>Kills the message that is open, as KH does at the prompt.</summary>
    [RelayCommand]
    public async Task KillSelectedAsync()
    {
        if (SelectedMessage is not { } row)
        {
            Status = "Select a message first.";
            return;
        }

        // Killing mail is the one action here that cannot be undone, and it is
        // reached by a single click in the message reader, so it is asked first
        // for the same reason old mail is.
        if (ConfirmAsync is null)
        {
            Status = $"Nothing killed: message {row.Number} would go, and the window did not ask.";
            return;
        }

        bool agreed = await ConfirmAsync(new ConfirmRequest
        {
            Title = "Kill this message?",
            Message = $"Message {row.Number} will be deleted for good. It cannot be brought back, " +
                      "and any station that sent it will not know it is gone.",
            ConfirmLabel = "Kill",
        });

        if (!agreed)
        {
            Status = "Nothing was killed.";
            return;
        }

        bool killed = await _store.KillAsync(row.Number);

        Status = killed
            ? $"Message {row.Number} killed."
            : $"Message {row.Number} was already gone.";

        Refresh();
    }

    /// <summary>Opens the compose fields.</summary>
    [RelayCommand]
    public void StartCompose()
    {
        IsComposing = true;
        Status = "Write a message, then Send. It is held here until it is forwarded.";
    }

    [RelayCommand]
    public void CancelCompose()
    {
        IsComposing = false;
        ComposeTo = "";
        ComposeSubject = "";
        ComposeBody = "";
    }

    /// <summary>
    /// Stores the message written here. It is a private message from this
    /// board, held in the mailbox like any other, so forwarding and the FBB
    /// exchange treat it no differently.
    /// </summary>
    [RelayCommand]
    public async Task SendAsync()
    {
        string to = ComposeTo.Trim().ToUpperInvariant();

        if (to.Length == 0)
        {
            Status = "A callsign is needed before the message can be sent.";
            return;
        }

        // The store speaks FBB, which ends every line with CR.
        string body = ComposeBody.Replace("\r\n", "\n").Replace('\n', '\r');

        var message = new BbsMessage
        {
            Type = B2MessageType.Private,
            From = _boardCall,
            To = [to],
            Subject = ComposeSubject.Trim(),
            Body = body,
        };

        BbsMessage stored = await _store.StoreAsync(message);

        CancelCompose();
        Refresh();

        SelectedMessage = Messages.FirstOrDefault(row => row.Number == stored.Number);
        Status = $"Message {stored.Number} to {to} stored.";
    }
}

/// <summary>One message as the window shows it.</summary>
public sealed class BbsMessageRow
{
    public required int Number { get; init; }

    public required string Type { get; init; }

    /// <summary>The one-letter badge in the list: P for personal, B for a bulletin.</summary>
    public required string TypeLetter { get; init; }

    public required string From { get; init; }

    public required string To { get; init; }

    public required string Subject { get; init; }

    public required string Date { get; init; }

    /// <summary>The message size, so a long one can be seen before it is opened.</summary>
    public required string SizeText { get; init; }

    /// <summary>True when nobody has read this message on this board.</summary>
    public required bool IsUnread { get; init; }

    /// <summary>An unread subject is bold, so it stands out in the list.</summary>
    public FontWeight SubjectWeight => IsUnread ? FontWeight.Bold : FontWeight.Normal;

    public string Summary => $"{Number}  {From,-10} {To,-12} {Subject}";

    public static BbsMessageRow Create(BbsMessage message, string boardCall)
    {
        bool bulletin = message.Type == B2MessageType.Bulletin;

        // Body and attachments are the bytes that will be forwarded.
        int bytes = System.Text.Encoding.ASCII.GetByteCount(message.Body)
                    + message.Attachments.Sum(attachment => attachment.Content.Length);

        return new BbsMessageRow
        {
            Number = message.Number,
            Type = bulletin ? "Bulletin" : "Private",
            TypeLetter = bulletin ? "B" : "P",
            From = message.From,
            To = string.Join(",", message.To),
            Subject = message.Subject,
            Date = message.Date,
            SizeText = bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:F1} kB",
            IsUnread = !message.HasBeenReadBy(boardCall),
        };
    }
}

/// <summary>One bulletin area in the housekeeping list.</summary>
public sealed partial class AreaExpiryRow : ObservableObject
{
    public required string Area { get; init; }

    /// <summary>Bulletins held in this area right now.</summary>
    public required int Count { get; init; }

    /// <summary>This area's own number, or 0 to follow the node number.</summary>
    [ObservableProperty] private int _days;

    /// <summary>What the sysop typed for this area; 0 follows the node number.</summary>
    [ObservableProperty] private string _daysInput = "0";

    public string DaysText => Days.ToString();

    public string Summary => Count == 0 ? $"{Area}  (empty)" : $"{Area}  ({Count})";

    partial void OnDaysChanged(int value) => OnPropertyChanged(nameof(DaysText));
}
