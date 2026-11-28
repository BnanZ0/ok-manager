using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ScriptManager.App.ViewModels;

namespace ScriptManager.App.Views;

public partial class ScriptsView : UserControl
{
    public ScriptsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ScriptsViewModel vm)
            {
                vm.PickFolderHandler = PickFolderAsync;
                vm.ConfirmHandler = ConfirmAsync;
            }
        };
    }

    private async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        return await new ConfirmWindow(title, message, confirmText).ShowDialog<bool>(owner);
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
