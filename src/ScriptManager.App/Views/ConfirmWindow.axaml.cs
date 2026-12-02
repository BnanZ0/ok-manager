using Avalonia.Controls;

namespace ScriptManager.App.Views;

/// <summary>Modal confirmation or single-button alert. <c>ShowDialog&lt;bool&gt;</c> returns true when confirmed.</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow()
    {
        InitializeComponent();
    }

    public ConfirmWindow(string title, string message, string confirmText, bool showCancel = true) : this()
    {
        Title = title;
        HeaderText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        ConfirmButton.IsDefault = !showCancel;
        ConfirmButton.Click += (_, _) => Close(true);
        CancelButton.IsVisible = showCancel;
        CancelButton.Click += (_, _) => Close(false);
    }
}
