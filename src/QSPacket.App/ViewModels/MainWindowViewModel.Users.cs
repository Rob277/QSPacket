using CommunityToolkit.Mvvm.Input;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The user directory is a second view of the mailbox's user list, so it is
/// opened from the window like the log and the forwarding queue, and this part
/// only asks for it.
/// </summary>
public sealed partial class MainWindowViewModel
{
    [RelayCommand]
    private void OpenUserDirectory() => WindowRequested?.Invoke(this, "users");
}
