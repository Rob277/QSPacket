using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Bbs;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The user directory: who has used the mailbox, what the sysop wrote about
/// them, and the two limits that decide whether they are let in and how much
/// they may send.
/// <para>
/// The store is passed in, not reached for, so a test can use a temporary file
/// and the window can never edit a store the node does not have.
/// </para>
/// </summary>
public sealed partial class UserDirectoryViewModel : ObservableObject
{
    private readonly BbsUserStore _users;

    public UserDirectoryViewModel(BbsUserStore users)
    {
        _users = users ?? throw new ArgumentNullException(nameof(users));
        Reload();
    }

    /// <summary>Asked before a block, because a block turns a station away at the door.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmAsync { get; set; }

    public ObservableCollection<DirectoryEntry> Entries { get; } = [];

    [ObservableProperty] private string _search = "";

    /// <summary>The three views of the list: everyone, the White Pages, the blocks.</summary>
    public IReadOnlyList<string> Filters { get; } = ["All", "Listed", "Blocked"];

    [ObservableProperty] private string _filter = "All";

    [ObservableProperty] private DirectoryEntry? _selected;

    [ObservableProperty] private string _countLine = "";

    /// <summary>What the window says after a save, a block or a problem.</summary>
    [ObservableProperty] private string _notice = "";

    // ------------------------------------------------------------- edit fields

    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editHomeBbs = "";
    [ObservableProperty] private string _editNote = "";
    [ObservableProperty] private int _editPerDay;
    [ObservableProperty] private int _editMaxHeld;
    [ObservableProperty] private bool _editBlocked;

    /// <summary>
    /// Whether this user appears in the White Pages a caller can read on air.
    /// Off unless the sysop says so: being in a directory is the user's choice.
    /// </summary>
    [ObservableProperty] private bool _editListed;
    [ObservableProperty] private string _editBlockReason = "";
    [ObservableProperty] private string _editProblem = "";

    /// <summary>The record behind the selection, or null when none is chosen.</summary>
    public BbsUserRecord? Record => Selected is null ? null : _users.Find(Selected.Call);

    partial void OnSearchChanged(string value) => Reload();

    partial void OnFilterChanged(string value) => Reload();

    partial void OnSelectedChanged(DirectoryEntry? value) => Fill();

    /// <summary>Fills the list from the store, keeping the chosen call if it is still there.</summary>
    public void Reload()
    {
        string? chosen = Selected?.Call;

        var all = _users.All();
        IReadOnlyList<BbsUserRecord> hit = UserDirectory.Search(all, Search);

        if (Filter == "Listed") hit = [.. hit.Where(record => record.Listed)];
        else if (Filter == "Blocked") hit = [.. hit.Where(record => record.Blocked)];

        Entries.Clear();
        foreach (var record in hit) Entries.Add(UserDirectory.Describe(record));

        Selected = Entries.FirstOrDefault(e => e.Call.Equals(chosen, StringComparison.OrdinalIgnoreCase))
                   ?? Entries.FirstOrDefault();

        CountLine = $"showing {Entries.Count} of {all.Count} user(s)";

        if (Entries.Count == 0)
            Notice = all.Count == 0 ? "No callers yet. The first one to log in appears here." : "No call sign or note matches that.";
        else if (Notice.StartsWith("No callers", StringComparison.Ordinal) || Notice.StartsWith("No call sign", StringComparison.Ordinal))
            Notice = "";
    }

    private void Fill()
    {
        EditProblem = "";

        if (Record is not { } record)
        {
            EditName = EditHomeBbs = EditNote = EditBlockReason = "";
            EditPerDay = 0;
            EditMaxHeld = 0;
            EditBlocked = false;
            EditListed = false;
            return;
        }

        EditName = record.Name;
        EditHomeBbs = record.HomeBbs;
        EditNote = record.Note;
        EditPerDay = record.MessagesPerDay;
        EditMaxHeld = record.MaxHeld;
        EditBlocked = record.Blocked;
        EditBlockReason = record.BlockReason;
        EditListed = record.Listed;
    }

    /// <summary>
    /// Saves the profile. A block is asked about first, because it refuses the
    /// station at the door and the sysop should mean it.
    /// </summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        if (Record is not { } record)
        {
            EditProblem = "Choose a caller first.";
            return;
        }

        if (UserDirectory.CheckCall(record.Call) is { } callProblem)
        {
            EditProblem = callProblem;
            return;
        }

        if (UserDirectory.CheckLimit("Messages a day", EditPerDay, UserDirectory.MaxPerDay) is { } perDayProblem)
        {
            EditProblem = perDayProblem;
            return;
        }

        if (UserDirectory.CheckLimit("Messages held", EditMaxHeld, UserDirectory.MaxHeldLimit) is { } heldProblem)
        {
            EditProblem = heldProblem;
            return;
        }

        bool blocking = EditBlocked && !record.Blocked;

        if (blocking)
        {
            string question = $"{record.Call} will be refused at the mailbox door until the block is lifted. " +
                              "Nothing else about the record changes. Block it?";

            if (ConfirmAsync is null || !await ConfirmAsync("Block this call sign?", question, "Block"))
            {
                EditBlocked = false;
                Notice = "The block was not made.";
                EditProblem = "";
                return;
            }
        }

        record.Name = EditName.Trim();
        record.HomeBbs = EditHomeBbs.Trim().ToUpperInvariant();
        record.Note = UserDirectory.CleanNote(EditNote);
        record.MessagesPerDay = EditPerDay;
        record.MaxHeld = EditMaxHeld;
        record.Blocked = EditBlocked;
        record.BlockReason = EditBlocked ? EditBlockReason.Trim() : "";
        record.Listed = EditListed;

        // The password hash is not in the edit fields, so a profile save cannot
        // clear or change it: the store writes what the record still holds.
        _users.Save();

        string call = record.Call;
        Notice = EditBlocked && blocking
            ? $"{call} is blocked."
            : EditListed ? $"{call} saved and listed in the White Pages." : $"{call} saved.";
        EditProblem = "";
        Reload();
        Selected = Entries.FirstOrDefault(e => e.Call == call);
    }

    /// <summary>Lifts a block, which is the one action a sysop needs in a hurry.</summary>
    [RelayCommand]
    public void LiftBlock()
    {
        if (Record is not { } record) return;

        record.Blocked = false;
        record.BlockReason = "";
        _users.Save();

        Notice = $"{record.Call} may use the mailbox again.";
        EditBlocked = false;
        Reload();
    }


}
