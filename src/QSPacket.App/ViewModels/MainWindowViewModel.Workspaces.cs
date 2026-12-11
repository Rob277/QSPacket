using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace QSPacket.App.ViewModels;

/// <summary>
/// Which workspace the central host shows.
/// <para>
/// Navigation is a selection, not a restart: the node runtime, the console and
/// every session live on this one view model, so moving between the three
/// workspaces never creates a second copy of anything.
/// </para>
/// </summary>
public sealed partial class MainWindowViewModel
{
    public const string DashboardWorkspace = "dashboard";

    public const string ConsoleWorkspace = "console";

    public const string NetworkWorkspace = "network";

    /// <summary>The workspace on screen. The Dashboard is the landing page.</summary>
    [ObservableProperty] private string _selectedWorkspace = DashboardWorkspace;

    public bool IsDashboardWorkspace => SelectedWorkspace == DashboardWorkspace;

    public bool IsConsoleWorkspace => SelectedWorkspace == ConsoleWorkspace;

    public bool IsNetworkWorkspace => SelectedWorkspace == NetworkWorkspace;

    partial void OnSelectedWorkspaceChanged(string value)
    {
        OnPropertyChanged(nameof(IsDashboardWorkspace));
        OnPropertyChanged(nameof(IsConsoleWorkspace));
        OnPropertyChanged(nameof(IsNetworkWorkspace));

        // Viewing the Console clears the mark on the tab on screen.
        UpdateWatched();
        if (IsConsoleWorkspace) SelectedTerminal?.ClearUnread();
        NotifyUnread();
        OnPropertyChanged(nameof(ShowsNewLines));
    }

    [RelayCommand]
    private void SelectWorkspace(string? workspace)
    {
        if (workspace is DashboardWorkspace or ConsoleWorkspace or NetworkWorkspace)
            SelectedWorkspace = workspace;
    }

    [RelayCommand]
    private void ShowDashboard() => SelectedWorkspace = DashboardWorkspace;

    [RelayCommand]
    private void ShowConsole() => SelectedWorkspace = ConsoleWorkspace;

    [RelayCommand]
    private void ShowNetwork() => SelectedWorkspace = NetworkWorkspace;

    /// <summary>
    /// The landing page's main action. The connect bar belongs to the Console,
    /// so the button opens that workspace first: a bar that opened behind the
    /// dashboard would look like a button that did nothing.
    /// </summary>
    [RelayCommand]
    private void ConnectFromDashboard()
    {
        SelectedWorkspace = ConsoleWorkspace;
        OpenConnectCommand.Execute(null);
    }

    /// <summary>Opens the traffic monitor, which lives in the Network workspace.</summary>
    [RelayCommand]
    private void OpenTrafficFromDashboard()
    {
        SelectedWorkspace = NetworkWorkspace;
        State.ShowTable(6);
    }

    /// <summary>One port's traffic, in the Network workspace.</summary>
    [RelayCommand]
    private void ShowPortTrafficFromDashboard(int portNum)
    {
        SelectedWorkspace = NetworkWorkspace;
        State.ShowPortTrafficCommand.Execute(portNum);
    }
}
