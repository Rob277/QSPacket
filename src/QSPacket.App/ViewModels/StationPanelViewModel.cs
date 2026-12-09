using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace QSPacket.App.ViewModels;

/// <summary>
/// Everything the node knows about one call sign, in one panel: the licence,
/// what was heard, the routes, and its mail.
/// <para>
/// The point is to answer "who is this and is it working?" without leaving the
/// table the sysop was reading. A section with nothing in it keeps a sentence
/// from <c>StationViews</c> rather than going blank, because an empty box reads
/// as a fault and a sentence does not.
/// </para>
/// </summary>
public sealed partial class StationPanelViewModel : ObservableObject
{
    public StationPanelViewModel(
        string call,
        string licence,
        IReadOnlyList<string> heard,
        IReadOnlyList<string> routes,
        IReadOnlyList<string> mail)
    {
        Call = call;
        Licence = licence;

        Heard = new ObservableCollection<string>(heard);
        Routes = new ObservableCollection<string>(routes);
        Mail = new ObservableCollection<string>(mail);
    }

    public string Call { get; }

    /// <summary>The licence class and status, or a sentence saying why there is none.</summary>
    public string Licence { get; }

    public ObservableCollection<string> Heard { get; }
    public ObservableCollection<string> Routes { get; }
    public ObservableCollection<string> Mail { get; }

    /// <summary>Set by the owner: close the panel.</summary>
    public Action? OnClose { get; set; }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Dismiss() => OnClose?.Invoke();
}
