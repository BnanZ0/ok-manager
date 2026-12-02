using Avalonia.Controls;

namespace ScriptManager.App.Views;

public enum ClosePromptResult
{
    Cancel,
    MinimizeToTray,
    Exit
}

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

    public static Task<ClosePromptResult> ShowClosePromptAsync(
        Window owner,
        string title,
        string message,
        string minimizeText,
        string exitText)
    {
        var window = new ConfirmWindow
        {
            Title = title
        };
        window.HeaderText.Text = title;
        window.MessageText.Text = message;

        window.CancelButton.IsVisible = true;
        window.CancelButton.Click += (_, _) => window.Close(ClosePromptResult.Cancel);

        window.SecondaryButton.Content = minimizeText;
        window.SecondaryButton.IsVisible = true;
        window.SecondaryButton.Click += (_, _) => window.Close(ClosePromptResult.MinimizeToTray);

        window.ConfirmButton.Content = exitText;
        window.ConfirmButton.IsDefault = true;
        window.ConfirmButton.Click += (_, _) => window.Close(ClosePromptResult.Exit);

        return window.ShowDialog<ClosePromptResult>(owner);
    }
}
