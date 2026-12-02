using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ScriptManager.App.ViewModels;
using ScriptManager.App.Views;

namespace ScriptManager.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainVm = new MainViewModel();
            var mainWindow = new MainWindow
            {
                DataContext = mainVm,
            };

            desktop.ShutdownRequested += (_, _) =>
            {
                try
                {
                    Task.WhenAny(mainVm.ShutdownAsync(), Task.Delay(TimeSpan.FromSeconds(8)))
                        .GetAwaiter()
                        .GetResult();
                }
                catch
                {
                    // Ensure clean process exit.
                }
                finally
                {
                    mainVm.Dispose();
                }
            };

            desktop.MainWindow = mainWindow;

            var runQueue = desktop.Args is { Length: > 0 } args &&
                args.Any(a => string.Equals(a, "--run-queue", StringComparison.OrdinalIgnoreCase));

            mainWindow.Opened += async (_, _) =>
            {
                await mainVm.InitializeAsync();
                if (runQueue)
                {
                    await mainVm.QueueVm.StartQueueCommand.ExecuteAsync(null);
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
