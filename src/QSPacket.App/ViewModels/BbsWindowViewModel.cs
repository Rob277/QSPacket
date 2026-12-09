using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Packet.Fbb;
using QSPacket.Core.Bbs;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The mailbox window: read what the board holds, kill a message, and write a
/// new one, without knowing the command line.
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

    public BbsWindowViewModel(BbsStore store, string boardCall)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _boardCall = boardCall.Trim().ToUpperInvariant();

        Refresh();
    }

    /// <summary>One row per message, newest first.</summary>
    public ObservableCollection<BbsMessageRow> Messages { get; } = [];

    [ObservableProperty] private BbsMessageRow? _selectedMessage;

    /// <summary>The body of the message being read, with line endings the screen understands.</summary>
    [ObservableProperty] private string _body = "";

    [ObservableProperty] private string _status = "";

    /// <summary>Set while the compose fields are open.</summary>
    [ObservableProperty] private bool _isComposing;

    [ObservableProperty] private string _composeTo = "";
    [ObservableProperty] private string _composeSubject = "";
    [ObservableProperty] private string _composeBody = "";

    /// <summary>The board's own callsign, so the window says whose mail this is.</summary>
    public string BoardCall => _boardCall;

    partial void OnSelectedMessageChanged(BbsMessageRow? value)
    {
        if (value is null)
        {
            Body = "";
            return;
        }

        BbsMessage? message = _store.Find(value.Number);
        Body = message?.Body.Replace("\r\n", "\n").Replace('\r', '\n') ?? "";
    }

    /// <summary>Reads the store again, so a message that arrived on air shows up.</summary>
    [RelayCommand]
    public void Refresh()
    {
        int? keep = SelectedMessage?.Number;

        Messages.Clear();

        foreach (var message in _store.VisibleToSysop())
            Messages.Add(BbsMessageRow.Create(message));

        SelectedMessage = keep is { } number
            ? Messages.FirstOrDefault(row => row.Number == number)
            : Messages.FirstOrDefault();

        Status = Messages.Count == 0
            ? $"No messages held at {_boardCall}."
            : $"{Messages.Count} message(s) at {_boardCall}.";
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

    public required string From { get; init; }

    public required string To { get; init; }

    public required string Subject { get; init; }

    public required string Date { get; init; }

    public string Summary => $"{Number}  {From,-10} {To,-12} {Subject}";

    public static BbsMessageRow Create(BbsMessage message) => new()
    {
        Number = message.Number,
        Type = message.Type == B2MessageType.Bulletin ? "Bulletin" : "Private",
        From = message.From,
        To = string.Join(",", message.To),
        Subject = message.Subject,
        Date = message.Date,
    };
}
