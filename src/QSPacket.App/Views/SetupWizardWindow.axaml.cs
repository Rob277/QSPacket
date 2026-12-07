using Avalonia.Controls;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

public partial class SetupWizardWindow : Window
{
    public SetupWizardWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is SetupWizardViewModel vm)
        {
            // The view model asks to close; the window decides how.
            vm.CloseRequested += (_, saved) => Close(saved);
        }
    }
}
