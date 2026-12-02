using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.App.ViewModels;

public sealed record InstallResult(bool Succeeded, bool Cancelled, string? Error)
{
    public static readonly InstallResult Success = new(true, false, null);
    public static readonly InstallResult WasCancelled = new(false, true, null);
    public static InstallResult Failed(string error) => new(false, false, error);
}

/// <summary>State of the modal download/install window.</summary>
public partial class InstallDialogViewModel : ViewModelBase
{
    private readonly CancellationTokenSource _cts;

    public InstallDialogViewModel(string projectName, CancellationTokenSource cts)
    {
        ProjectName = projectName;
        _cts = cts;
        _stage = Loc.Get("Install_FetchingVersion");
    }

    public string ProjectName { get; }
    public string Title => Loc.Format("Install_TitleFmt", ProjectName);

    /// <summary>Raised when the window should close.</summary>
    public event Action? CloseRequested;

    [ObservableProperty]
    private string _stage;

    [ObservableProperty]
    private string _detail = string.Empty;

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private bool _isIndeterminate = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private bool _isRunning = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private bool _isCancelling;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    public bool CanCancel => IsRunning && !IsCancelling;

    public void Report(InstallProgressReport report)
    {
        if (IsCancelling) return;
        Stage = report.Stage;
        Detail = report.Detail ?? string.Empty;
        Percent = report.Percentage;
        IsIndeterminate = false;
    }

    public void SetStage(string stage)
    {
        Stage = stage;
        Detail = string.Empty;
        IsIndeterminate = true;
    }

    public void Fail(string message)
    {
        IsRunning = false;
        HasError = true;
        Stage = Loc.Get("Install_Failed");
        ErrorMessage = message;
    }

    public void RequestClose()
    {
        IsRunning = false;
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    public void Cancel()
    {
        if (!IsRunning || IsCancelling) return;
        IsCancelling = true;
        Stage = Loc.Get("Install_Cancelling");
        Detail = string.Empty;
        IsIndeterminate = true;
        _cts.Cancel();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
