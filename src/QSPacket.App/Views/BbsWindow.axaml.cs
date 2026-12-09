using Avalonia.Controls;

namespace QSPacket.App.Views;

/// <summary>
/// The mailbox window. Everything it does goes through the store the node
/// already uses, so nothing here is a second copy of the mailbox.
/// </summary>
public partial class BbsWindow : Window
{
    public BbsWindow()
    {
        InitializeComponent();
    }
}
