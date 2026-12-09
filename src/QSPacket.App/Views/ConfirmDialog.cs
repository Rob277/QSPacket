using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace QSPacket.App.Views;

/// <summary>
/// A plain yes/no dialog, built in code so it inherits none of the page styles.
/// <para>
/// Used for actions that reach the network or end a session. The point is to
/// make the choice deliberate, not to make the window pretty.
/// </para>
/// </summary>
internal static class ConfirmDialog
{
    /// <summary>
    /// Shows the dialog over <paramref name="owner"/> and returns true when the
    /// confirm button was pressed.
    /// </summary>
    public static async Task<bool> ShowAsync(
        Window owner, string title, string message, string confirmLabel)
    {
        // The dialog borrows the owner's surface brush: a transparent
        // background leaves the window underneath showing through.
        var dialog = new Window
        {
            Title = title,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = owner.Background,
        };

        bool confirmed = false;

        var confirmButton = new Button
        {
            Content = confirmLabel,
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
            Padding = new Thickness(20),
            Child = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 15,
                        FontWeight = FontWeight.SemiBold,
                    },
                    new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12.5,
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancelButton, confirmButton },
                    },
                },
            },
        };

        await dialog.ShowDialog(owner);
        return confirmed;
    }
}
