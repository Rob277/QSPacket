using Avalonia.Controls;
using Avalonia.Interactivity;

namespace QSPacket.App.Views;

/// <summary>
/// The user directory window. It holds no logic: the view model decides what a
/// save or a block means, and the window only owns the dialog that asks about
/// the block.
/// </summary>
public sealed partial class UserDirectoryWindow : Window
{
    public UserDirectoryWindow() => InitializeComponent();

    /// <summary>
    /// A block is the one action here that turns a station away, so it is asked
    /// about over this window rather than the main one.
    /// </summary>
    public void AskBeforeBlocking()
    {
        if (DataContext is ViewModels.UserDirectoryViewModel vm)
            vm.ConfirmAsync = (title, message, label) => ConfirmDialog.ShowAsync(this, title, message, label);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
