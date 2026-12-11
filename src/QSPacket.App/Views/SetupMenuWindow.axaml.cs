using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

public partial class SetupMenuWindow : Window
{
    /// <summary>True once the sysop has agreed to lose unsaved edits.</summary>
    private bool _discardApproved;

    /// <summary>The view model whose section changes this window follows.</summary>
    private SetupMenuViewModel? _watched;

    /// <summary>The field lit by the last search hit, and the timer that dims it.</summary>
    private Control? _revealed;

    private readonly DispatcherTimer _revealTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    public SetupMenuWindow()
    {
        InitializeComponent();

        // The title-bar X and Cancel both reach Close, so the question is asked
        // here, once, rather than in each button.
        Closing += OnWindowClosing;

        _revealTimer.Tick += (_, _) =>
        {
            _revealTimer.Stop();
            _revealed?.Classes.Remove("revealed");
            _revealed = null;
        };
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_discardApproved) return;
        if (DataContext is not SetupMenuViewModel vm || !vm.IsDirty) return;

        e.Cancel = true;

        if (!await vm.ConfirmDiscardAsync()) return;

        _discardApproved = true;
        Close();
    }

    /// <summary>
    /// Opens the window on a named section, for settings another window depends
    /// on: the WX M applications panel sends the sysop here for the locator
    /// rather than describing where to find it.
    /// </summary>
    public void ShowSection(string section)
    {
        if (DataContext is not SetupMenuViewModel vm) return;

        // "identity" is the older name for the Station section, kept because
        // the Applications window still asks for it by that name.
        vm.SelectedSection = section.Equals("identity", StringComparison.OrdinalIgnoreCase)
            ? "Station"
            : section;
    }

    /// <summary>
    /// Opens a section and puts the cursor in one field of it, found by tab and
    /// directive. The palette uses this, so a sysop who types PTT lands on the
    /// field rather than at the top of the Ports page.
    /// </summary>
    public void ShowSetting(string tab, string directive)
    {
        SettingHit? hit = SetupMenuViewModel.Catalogue.FirstOrDefault(h =>
            h.Directive.Equals(directive, StringComparison.OrdinalIgnoreCase) &&
            h.Tab.Equals(tab, StringComparison.OrdinalIgnoreCase));

        if (hit is null)
        {
            // A directive that moved still opens its page rather than nothing.
            ShowSection(tab);
            return;
        }

        Reveal(hit);
    }

    /// <summary>The list on the left sets which section is on screen.</summary>
    private void OnSectionSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is SetupMenuViewModel vm &&
            Sections.SelectedItem is ListBoxItem item &&
            item.Content is string section)
        {
            vm.SelectedSection = section;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not SetupMenuViewModel vm) return;

        // The content panels follow SelectedSection, so the list must follow it as
        // well: a search hit or another window can set the section without a
        // click, and a list that still highlights the old one is a lie.
        if (_watched is not null) _watched.PropertyChanged -= OnViewModelPropertyChanged;
        _watched = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;

        vm.CloseRequested += (_, saved) => Close(saved);

        // The licence tab needs to ask for a path and to confirm a download.
        // Both are view concerns, so they are wired here rather than in the
        // view model, which stays free of window types.
        vm.Licenses.RequestPathAsync = ShowPathPickerAsync;
        vm.Licenses.ConfirmAsync = ShowConfirmationAsync;
        vm.Models.ConfirmAsync = ShowConfirmationAsync;
        vm.ConfirmAsync = ShowConfirmationAsync;
        vm.RequestPathAsync = ShowPathPickerAsync;

        // Open on the first section, so the window never shows an empty host.
        if (Sections.SelectedIndex < 0) Sections.SelectedIndex = 0;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SetupMenuViewModel.SelectedSection)) SyncSectionList();
    }

    /// <summary>Highlights the section the view model says is on screen.</summary>
    private void SyncSectionList()
    {
        if (DataContext is not SetupMenuViewModel vm) return;

        for (int i = 0; i < Sections.ItemCount; i++)
        {
            if (Sections.Items[i] is ListBoxItem item &&
                item.Content is string name &&
                name.Equals(vm.SelectedSection, StringComparison.OrdinalIgnoreCase))
            {
                if (Sections.SelectedIndex != i) Sections.SelectedIndex = i;
                return;
            }
        }
    }

    /// <summary>
    /// Jumps to the section a search hit lives in. The view model knows where a
    /// setting is; only the window can move the section list.
    /// </summary>
    private void OnSearchResultSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not SetupMenuViewModel vm) return;
        if (sender is not ListBox list || list.SelectedItem is not SettingHit hit) return;

        Reveal(hit);

        // The next search starts clean, and clearing the box drops the list.
        list.SelectedItem = null;
        vm.SearchText = "";
    }

    /// <summary>
    /// Opens the section a search hit lives in and puts the cursor in its field.
    /// A field kept back by Advanced is shown first, so the result never points
    /// at nothing.
    /// </summary>
    internal void Reveal(SettingHit hit)
    {
        ShowSection(hit.Tab);

        // An action has no field to point at.
        if (hit.Control.Length > 0) _ = RevealControlAsync(hit.Control);
    }

    private async Task RevealControlAsync(string name)
    {
        // Let the section show and lay out before looking for the field.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);

        if (this.FindControl<Control>(name) is not { } control) return;

        if (!control.IsEffectivelyVisible &&
            DataContext is SetupMenuViewModel vm &&
            HasAdvancedAncestor(control))
        {
            vm.ShowAdvanced = true;

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        }

        control.BringIntoView();
        control.Focus();

        // A short flash, not an animation: the eye finds the field and the
        // colour is gone before it becomes decoration.
        _revealTimer.Stop();
        _revealed?.Classes.Remove("revealed");
        _revealed = control;
        control.Classes.Add("revealed");
        _revealTimer.Start();
    }

    /// <summary>True when the control sits inside a block kept back by Advanced.</summary>
    private static bool HasAdvancedAncestor(Control control)
    {
        for (StyledElement? parent = control.Parent; parent is not null; parent = parent.Parent)
            if (parent.Classes.Contains("advanced")) return true;

        return false;
    }

    /// <summary>
    /// Saves one port's settings to a file of its own. The block is the saved
    /// configuration, not the form: a half-typed port is not worth copying to
    /// another node.
    /// </summary>
    private async void OnExportPortClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SetupMenuViewModel vm || vm.SelectedPort is null) return;

        string text = vm.ExportPortBlock(vm.SelectedPort.PortNum);

        if (text.Length == 0)
        {
            vm.PortBlockMessage = "That port has no saved settings yet. Save the configuration first.";
            return;
        }

        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export port block",
                SuggestedFileName = $"port{vm.SelectedPort.PortNum}{QSPacket.Core.Config.PortBlock.FileExtension}",
                DefaultExtension = "port",
                FileTypeChoices =
                [
                    new FilePickerFileType("QSPacket port block") { Patterns = ["*.port", "*.txt"] },
                ],
            });

            if (file is null) return;

            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text);

            vm.PortBlockMessage = $"Port {vm.SelectedPort.PortNum} saved to {file.Name}.";
        }
        catch (Exception ex)
        {
            vm.PortBlockMessage = $"The block could not be saved: {ex.Message}";
        }
    }

    /// <summary>
    /// Reads a block file into the working copy. The file is written by Apply,
    /// as every other edit in this window is.
    /// </summary>
    private async void OnImportPortClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SetupMenuViewModel vm) return;

        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import port block",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("QSPacket port block") { Patterns = ["*.port", "*.txt"] },
                    FilePickerFileTypes.All,
                ],
            });

            if (files.Count == 0) return;

            string? path = files[0].TryGetLocalPath();
            if (path is null) return;

            vm.PortBlockMessage = vm.ImportPortBlock(await File.ReadAllTextAsync(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.PortBlockMessage = $"The block could not be read: {ex.Message}";
        }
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
