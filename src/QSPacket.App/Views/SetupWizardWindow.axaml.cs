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
            // A PTT test puts a carrier on the air, so the window asks first.
            vm.ConfirmAsync = request =>
                ConfirmDialog.ShowAsync(this, request.Title, request.Message, request.ConfirmLabel);

            // The view model asks to close; the window decides how.
            vm.CloseRequested += (_, saved) => Close(saved);
        }
    }
}
