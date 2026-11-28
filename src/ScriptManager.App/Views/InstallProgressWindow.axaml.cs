using Avalonia.Controls;
using ScriptManager.App.ViewModels;

namespace ScriptManager.App.Views;

/// <summary>Modal window shown while a project downloads and installs; blocks the main window.</summary>
public partial class InstallProgressWindow : Window
{
    private bool _closeRequested;

    public InstallProgressWindow()
    {
        InitializeComponent();
    }

    public InstallProgressWindow(InstallDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += () =>
        {
            _closeRequested = true;
            Close();
        };

        // Closing with the title-bar X while running cancels the install.
        Closing += (_, _) =>
        {
            if (!_closeRequested && viewModel.IsRunning)
            {
                viewModel.Cancel();
            }
        };
    }
}
