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
                    new FilePickerFileType("FCC licence archive")
                    {
                        Patterns = ["*.zip"],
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
    private async Task<bool> ShowConfirmationAsync(ConfirmRequest request)
    {
        // The dialog is built here rather than in XAML, so it inherits no
        // styles. A transparent background was the old choice and it left the
        // setup menu visible through the dialog; borrowing the owner's surface
        // brush keeps it opaque and matching the window it belongs to.
        var dialog = new Window
        {
            Title = request.Title,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background,
        };

        bool confirmed = false;

        var confirmButton = new Button
        {
            Content = request.ConfirmLabel,
            MinWidth = 110,
            IsDefault = true,
        };

        var cancelButton = new Button
        {
            Content = "Cancel",
            MinWidth = 88,
            IsCancel = true,
        };

        confirmButton.Click += (_, _) => { confirmed = true; dialog.Close(); };
        cancelButton.Click += (_, _) => dialog.Close();

        dialog.Content = new Border
        {
            Padding = new Avalonia.Thickness(20),
            Child = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = request.Title,
                        FontSize = 15,
                        FontWeight = Avalonia.Media.FontWeight.SemiBold,
                    },
                    new TextBlock
                    {
                        Text = request.Message,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                        FontSize = 12.5,
                    },
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancelButton, confirmButton },
                    },
                },
            },
        };

        await dialog.ShowDialog(this);
        return confirmed;
    }
}
