using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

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

    /// <summary>
    /// The saved width of the message list. The window that owns the layout sets
    /// it before the window opens and is told the new width after a drag.
    /// </summary>
    public double MailListWidth { get; set; }

    /// <summary>Called with the dragged width, so the layout can remember it.</summary>
    public Action<double>? WidthRecorded { get; set; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (MailListWidth > 0) ListColumn.Width = new GridLength(MailListWidth);
    }

    private void OnListSplitterDragCompleted(object? sender, VectorEventArgs e) =>
        WidthRecorded?.Invoke(ListColumn.ActualWidth);

    private ColumnDefinition ListColumn => MailGrid.ColumnDefinitions[0];
}
