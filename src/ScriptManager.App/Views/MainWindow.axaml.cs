using Avalonia.Controls;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Localization;

namespace ScriptManager.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.ShowInstallDialogHandler = dialog => new InstallProgressWindow(dialog).ShowDialog(this);
                vm.ShowAlertHandler = (title, message) =>
                    new ConfirmWindow(title, message, Loc.Get("Common_Ok"), showCancel: false).ShowDialog<bool>(this);
            }
        };
    }
}
