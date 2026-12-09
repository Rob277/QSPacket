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

    [ObservableProperty] private DirectoryEntry? _selected;

    [ObservableProperty] private string _countLine = "";

    /// <summary>What the window says after a save, a block or a problem.</summary>
    [ObservableProperty] private string _notice = "";

    // ------------------------------------------------------------- edit fields

    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editHomeBbs = "";
    [ObservableProperty] private string _editNote = "";
    [ObservableProperty] private string _editPerDay = "0";
    [ObservableProperty] private string _editMaxHeld = "0";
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

    partial void OnSelectedChanged(DirectoryEntry? value) => Fill();

    /// <summary>Fills the list from the store, keeping the chosen call if it is still there.</summary>
    public void Reload()
    {
        string? chosen = Selected?.Call;

        var all = _users.All();
        var hit = UserDirectory.Search(all, Search);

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
            EditPerDay = EditMaxHeld = "0";
            EditBlocked = false;
            EditListed = false;
            return;
        }

        EditName = record.Name;
        EditHomeBbs = record.HomeBbs;
        EditNote = record.Note;
        EditPerDay = record.MessagesPerDay.ToString(System.Globalization.CultureInfo.InvariantCulture);
        EditMaxHeld = record.MaxHeld.ToString(System.Globalization.CultureInfo.InvariantCulture);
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

        if (!TryRead(EditPerDay, UserDirectory.MaxPerDay, "Messages a day", out int perDay, out string? problem)
            || !TryRead(EditMaxHeld, UserDirectory.MaxHeldLimit, "Messages held", out int maxHeld, out problem))
        {
            EditProblem = problem;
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
        record.MessagesPerDay = perDay;
        record.MaxHeld = maxHeld;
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

    private static bool TryRead(string text, int maximum, string field, out int value, out string? problem)
    {
        problem = null;

        if (!int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out value))
        {
            problem = $"{field} must be a whole number, or 0 for no limit.";
            return false;
        }

        problem = UserDirectory.CheckLimit(field, value, maximum);
        return problem is null;
    }
}
