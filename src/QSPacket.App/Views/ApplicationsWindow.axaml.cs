using Avalonia.Controls;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

public partial class ApplicationsWindow : Window
{
    public ApplicationsWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not ApplicationsViewModel vm) return;

        vm.CloseRequested += (_, saved) => Close(saved);
    }
}
