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

        // A panel that depends on a setting elsewhere (WX needs the locator)
        // sends the sysop to the Setup tab that holds it, rather than telling
        // them to find it themselves.
        vm.OpenSetupSection = section =>
            (Owner as MainWindow)?.OpenSetupTab(section);
    }
}
