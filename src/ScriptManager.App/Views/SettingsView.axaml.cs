using Avalonia.Controls;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Localization;

namespace ScriptManager.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SettingsViewModel vm)
            {
                vm.ConfirmHandler = ConfirmAsync;
                vm.AlertHandler = AlertAsync;
            }
        };
    }

    private async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        return await new ConfirmWindow(title, message, confirmText).ShowDialog<bool>(owner);
    }

    private async Task AlertAsync(string title, string message)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await new ConfirmWindow(title, message, Loc.Get("Common_Ok"), showCancel: false).ShowDialog<bool>(owner);
    }
}
