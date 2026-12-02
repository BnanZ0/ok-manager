using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed partial class EmulatorInstanceItemViewModel : ViewModelBase
{
    private readonly EmulatorManagerService _manager;
    private readonly Action<string>? _setStatusBar;

    public EmulatorInstanceItemViewModel(
        EmulatorInstanceInfo info,
        EmulatorManagerService manager,
        Action<string>? setStatusBar = null)
    {
        _manager = manager;
        _setStatusBar = setStatusBar;
        Info = info;
        _name = info.Name;
        _adbAddress = info.AdbAddress;
        _status = info.Status;
        _resolutionText = info.Width.HasValue && info.Height.HasValue
            ? $"{info.Width} x {info.Height}"
            : string.Empty;
    }

    public EmulatorInstanceInfo Info { get; private set; }
    public string InstanceKey => Info.InstanceKey;
    public string BrandName => Info.BrandName;
    public string Index => Info.Index;
    public string IndexBadge => $"#{Info.Index}";

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _adbAddress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResolution))]
    private string _resolutionText;

    public bool HasResolution => !string.IsNullOrEmpty(ResolutionText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    private EmulatorInstanceStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorMessage))]
    private string? _errorMessage;

    public bool HasErrorMessage => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool IsRunning => Status == EmulatorInstanceStatus.Online;
    public bool CanStart => !IsBusy && Status is EmulatorInstanceStatus.Offline or EmulatorInstanceStatus.Unknown or EmulatorInstanceStatus.Error;
    public bool CanStop => !IsBusy && Status is EmulatorInstanceStatus.Online or EmulatorInstanceStatus.Starting;

    public string StatusText => Status switch
    {
        EmulatorInstanceStatus.Online => "运行中",
        EmulatorInstanceStatus.Starting => "启动中...",
        EmulatorInstanceStatus.Stopping => "停止中...",
        EmulatorInstanceStatus.Offline => "已停止",
        EmulatorInstanceStatus.Error => "异常",
        _ => "未知"
    };

    public void UpdateFrom(EmulatorInstanceInfo info)
    {
        Info = info;
        Name = info.Name;
        AdbAddress = info.AdbAddress;
        ResolutionText = info.Width.HasValue && info.Height.HasValue
            ? $"{info.Width} x {info.Height}"
            : string.Empty;
        if (!IsBusy)
        {
            Status = info.Status;
        }
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (!CanStart) return;

        IsBusy = true;
        ErrorMessage = null;
        Status = EmulatorInstanceStatus.Starting;
        _setStatusBar?.Invoke($"正在启动 {BrandName} 实例 #{Index}（{Name}）...");

        try
        {
            var updated = await _manager.StartInstanceAsync(
                Info,
                status => Dispatcher.UIThread.Post(() => Status = status));
            Info = updated;
            Name = updated.Name;
            AdbAddress = updated.AdbAddress;
            Status = updated.Status;
            _setStatusBar?.Invoke($"{BrandName} 实例 #{Index}（{Name}）已启动。");
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            Status = EmulatorInstanceStatus.Error;
            _setStatusBar?.Invoke($"启动 {BrandName} 实例 #{Index} 失败: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        if (!CanStop) return;

        IsBusy = true;
        ErrorMessage = null;
        Status = EmulatorInstanceStatus.Stopping;
        _setStatusBar?.Invoke($"正在停止 {BrandName} 实例 #{Index}（{Name}）...");

        try
        {
            var updated = await _manager.StopInstanceAsync(
                Info,
                status => Dispatcher.UIThread.Post(() => Status = status));
            Info = updated;
            Name = updated.Name;
            AdbAddress = updated.AdbAddress;
            Status = updated.Status;
            _setStatusBar?.Invoke($"{BrandName} 实例 #{Index}（{Name}）已停止。");
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            Status = EmulatorInstanceStatus.Error;
            _setStatusBar?.Invoke($"停止 {BrandName} 实例 #{Index} 失败: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }
}

public sealed partial class EmulatorViewModel : ViewModelBase
{
    private readonly EmulatorManagerService _manager;
    private readonly Action<string>? _setStatusBar;

    public EmulatorViewModel(EmulatorManagerService manager, Action<string>? setStatusBar = null)
    {
        _manager = manager;
        _setStatusBar = setStatusBar;
    }

    public ObservableCollection<EmulatorInstanceItemViewModel> Instances { get; } = new();

    public event Action<IReadOnlyList<EmulatorInstanceInfo>>? InstancesUpdated;

    public void UpdateInstanceInfo(EmulatorInstanceInfo updated)
    {
        var existing = Instances.FirstOrDefault(i =>
            string.Equals(i.InstanceKey, updated.InstanceKey, StringComparison.OrdinalIgnoreCase));
        existing?.UpdateFrom(updated);
        InstancesUpdated?.Invoke(Instances.Select(i => i.Info).ToList());
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRefresh))]
    private bool _isScanning;

    [ObservableProperty]
    private string _statusMessage = "点击「扫描刷新」自动识别本机模拟器实例。";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyInstancesHint))]
    private bool _hasInstances;

    public bool CanRefresh => !IsScanning;
    public bool ShowEmptyInstancesHint => !HasInstances && !IsScanning;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsScanning) return;

        IsScanning = true;
        StatusMessage = "正在扫描本机模拟器实例...";
        OnPropertyChanged(nameof(ShowEmptyInstancesHint));

        try
        {
            var (_, instances) = await _manager.DiscoverAllAsync();

            var existingByKey = Instances.ToDictionary(i => i.InstanceKey, StringComparer.OrdinalIgnoreCase);
            var incomingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var info in instances)
            {
                incomingKeys.Add(info.InstanceKey);
                if (existingByKey.TryGetValue(info.InstanceKey, out var existing))
                {
                    existing.UpdateFrom(info);
                }
                else
                {
                    Instances.Add(new EmulatorInstanceItemViewModel(info, _manager, _setStatusBar));
                }
            }

            for (var i = Instances.Count - 1; i >= 0; i--)
            {
                if (!incomingKeys.Contains(Instances[i].InstanceKey))
                {
                    Instances.RemoveAt(i);
                }
            }

            HasInstances = Instances.Count > 0;
            InstancesUpdated?.Invoke(Instances.Select(i => i.Info).ToList());

            var runningCount = Instances.Count(i => i.IsRunning);
            StatusMessage = Instances.Count == 0
                ? "未检测到模拟器实例（支持 MuMu、雷电模拟器）。"
                : $"共识别 {Instances.Count} 个实例（{runningCount} 个运行中）。";
            _setStatusBar?.Invoke(StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = $"扫描模拟器实例失败: {ex.Message}";
            _setStatusBar?.Invoke(StatusMessage);
        }
        finally
        {
            IsScanning = false;
            OnPropertyChanged(nameof(ShowEmptyInstancesHint));
        }
    }
}
