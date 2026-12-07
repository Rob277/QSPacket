using Avalonia.Controls;
using Avalonia.Input;

namespace QSPacket.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
    }

    private void OnCommandKeyDown(object sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (DataContext is ViewModels.MainWindowViewModel vm)
            {
                vm.SendCommandCommand.Execute(null);
            }
        }
    }
}
