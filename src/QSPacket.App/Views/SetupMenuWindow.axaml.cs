using Avalonia.Controls;
using Avalonia.Platform.Storage;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

public partial class SetupMenuWindow : Window
{
    public SetupMenuWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Opens the window on a named tab, for settings another window depends on:
    /// the WX M applications panel sends the sysop here for the locator rather than
    /// describing where to find it.
    /// </summary>
    public void ShowSection(string section)
    {
        if (section.Equals("identity", StringComparison.OrdinalIgnoreCase))
            Tabs.SelectedItem = IdentityTab;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not SetupMenuViewModel vm) return;

        vm.CloseRequested += (_, saved) => Close(saved);

        // The licence tab needs to ask for a path and to confirm a download.
        // Both are view concerns, so they are wired here rather than in the
        // view model, which stays free of window types.
        vm.Licenses.RequestPathAsync = ShowPathPickerAsync;
        vm.Licenses.ConfirmAsync = ShowConfirmationAsync;
        vm.Models.ConfirmAsync = ShowConfirmationAsync;
        vm.RequestPathAsync = ShowPathPickerAsync;
    }

    /// <summary>
    /// Shows a file or folder picker. Returns null when the sysop cancels.
    /// </summary>
    private async Task<string?> ShowPathPickerAsync(PickerRequest request)
    {
        try
        {
            if (request.IsFolder)
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = request.Title,
                    AllowMultiple = false,
                });

                return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            }

            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = request.Title,
                AllowMultiple = false,
                FileTypeFilter =
                [
                    // A caller that knows what it wants (the Dire Wolf binary,
                    // for example) names its own patterns; the licence archive
                    // is the picker's default.
                    request.Patterns is null
                        ? new FilePickerFileType("FCC licence archive")
                        {
                            Patterns = ["*.zip"],
                        }
                        : new FilePickerFileType(request.TypeName ?? "Files")
                        {
                            Patterns = request.Patterns,
                        },
                    FilePickerFileTypes.All,
                ],
            });

            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }
        catch
        {
            // A picker that cannot open is not worth crashing over; the sysop
            // simply sees nothing happen and can type the path another way.
            return null;
        }
    }

    /// <summary>
    /// Asks the sysop to confirm a consequential action.
    /// <para>
    /// A plain message box, because the point is to make the network access
    /// deliberate rather than to make it pretty.
    /// </para>
    /// </summary>
    private Task<bool> ShowConfirmationAsync(ConfirmRequest request) =>
        ConfirmDialog.ShowAsync(this, request.Title, request.Message, request.ConfirmLabel);
}
