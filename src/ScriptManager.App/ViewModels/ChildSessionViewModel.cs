using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public partial class ChildSessionViewModel : ViewModelBase
{
    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;
    private bool _suppressSave;

    public ChildSessionViewModel(StateStoreService stateStore, AppState appState)
    {
        _stateStore = stateStore;
        _appState = appState;

        ResolutionPresets = new ObservableCollection<ChildSessionResolutionPreset>
        {
            new("1920 x 1080（全高清）", 1920, 1080),
            new("1600 x 900", 1600, 900),
            new("1280 x 720（标清）", 1280, 720),
            new("2560 x 1440（2K）", 2560, 1440),
            new("跟随主显示器", 0, 0, MatchPrimary: true)
        };

        _selectedResolution = ResolvePresetFromState(appState);
    }

    private ChildSessionResolutionPreset ResolvePresetFromState(AppState state)
        => state.ChildSessionMatchPrimary
            ? ResolutionPresets.Last()
            : ResolutionPresets.FirstOrDefault(p => p.Width == state.ChildSessionWidth && p.Height == state.ChildSessionHeight)
              ?? ResolutionPresets[0];

    /// <summary>Syncs resolution preset from <see cref="AppState"/> after async startup load.</summary>
    public void ApplyLoadedState()
    {
        _suppressSave = true;
        try
        {
            SelectedResolution = ResolvePresetFromState(_appState);
        }
        finally
        {
            _suppressSave = false;
        }
    }

    public ObservableCollection<ChildSessionResolutionPreset> ResolutionPresets { get; }
    public ObservableCollection<string> Diagnostics { get; } = new();

    [ObservableProperty]
    private ChildSessionResolutionPreset _selectedResolution;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected))]
    [NotifyPropertyChangedFor(nameof(CanConnect))]
    [NotifyPropertyChangedFor(nameof(CanDisconnect))]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusText))]
    private ChildSessionConnectionState _connectionState = ChildSessionConnectionState.Disconnected;

    [ObservableProperty]
    private bool _isPreviewVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWindows64BitDisplay))]
    private bool _isWindows64Bit;

    [ObservableProperty]
    private bool _isAdministrator;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChildSessionsEnabledDisplay))]
    private bool _isChildSessionsEnabled;

    [ObservableProperty]
    private string _termServiceStatus = "未检测";

    [ObservableProperty]
    private bool _isTermServiceRunning;

    [ObservableProperty]
    private string _scheduleServiceStatus = "未检测";

    [ObservableProperty]
    private bool _isScheduleServiceRunning;

    [ObservableProperty]
    private string _activeSessionDisplay = "无";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAgentConnectedDisplay))]
    private bool _isAgentConnected;

    [ObservableProperty]
    private bool _isEnvironmentReady;

    [ObservableProperty]
    private string _statusMessage = "请点击“检测环境”查看子会话就绪状态。";

    public bool IsConnected => ConnectionState == ChildSessionConnectionState.Connected;
    public bool CanConnect => ConnectionState is ChildSessionConnectionState.Disconnected or ChildSessionConnectionState.Error;
    public bool CanDisconnect => ConnectionState is ChildSessionConnectionState.Connected or ChildSessionConnectionState.Connecting;

    public string IsWindows64BitDisplay => IsWindows64Bit ? "是（64位）" : "否";
    public string IsChildSessionsEnabledDisplay => IsChildSessionsEnabled ? "已启用" : "未启用";
    public string IsAgentConnectedDisplay => IsAgentConnected ? "已连接" : "未连接";

    public string ConnectionStatusText => ConnectionState switch
    {
        ChildSessionConnectionState.Connected => "已连接",
        ChildSessionConnectionState.Connecting => "连接中...",
        ChildSessionConnectionState.Error => "连接出错",
        _ => "未连接"
    };

    public Func<Task>? CheckEnvironmentHandler { get; set; }
    public Func<Task>? RepairEnvironmentHandler { get; set; }
    public Func<Task>? ConnectHandler { get; set; }
    public Func<Task>? DisconnectHandler { get; set; }
    public Action<bool>? SetPreviewVisibilityHandler { get; set; }

    partial void OnSelectedResolutionChanged(ChildSessionResolutionPreset value)
    {
        if (value is null || _suppressSave) return;
        _appState.ChildSessionMatchPrimary = value.MatchPrimary;
        if (!value.MatchPrimary)
        {
            _appState.ChildSessionWidth = value.Width;
            _appState.ChildSessionHeight = value.Height;
        }
        _ = _stateStore.SaveAsync(_appState);
    }

    public void ApplyEnvironmentStatus(ChildSessionEnvironmentStatus status)
    {
        IsWindows64Bit = status.IsWindows64Bit;
        IsAdministrator = status.IsAdministrator;
        IsChildSessionsEnabled = status.IsChildSessionsEnabled;
        TermServiceStatus = status.TermServiceStatus;
        IsTermServiceRunning = status.IsTermServiceRunning;
        ScheduleServiceStatus = status.ScheduleServiceStatus;
        IsScheduleServiceRunning = status.IsScheduleServiceRunning;
        ActiveSessionDisplay = status.ActiveChildSessionId.HasValue
            ? $"会话 #{status.ActiveChildSessionId.Value}"
            : "无";
        IsAgentConnected = status.IsAgentConnected;
        IsEnvironmentReady = status.IsReady;

        Diagnostics.Clear();
        foreach (var msg in status.DiagnosticMessages)
        {
            Diagnostics.Add(msg);
        }

        StatusMessage = status.IsReady
            ? "环境检测通过，可以连接 Windows 子会话。"
            : "环境未就绪，请点击右上角“一键修复”。";
    }

    [RelayCommand]
    private async Task CheckEnvironmentAsync()
    {
        if (CheckEnvironmentHandler is not null)
        {
            await CheckEnvironmentHandler();
        }
    }

    [RelayCommand]
    private async Task RepairEnvironmentAsync()
    {
        if (RepairEnvironmentHandler is not null)
        {
            await RepairEnvironmentHandler();
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (ConnectHandler is not null)
        {
            await ConnectHandler();
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        if (DisconnectHandler is not null)
        {
            await DisconnectHandler();
        }
    }

    [RelayCommand]
    private void TogglePreview()
    {
        IsPreviewVisible = !IsPreviewVisible;
        SetPreviewVisibilityHandler?.Invoke(IsPreviewVisible);
    }

    [RelayCommand]
    private void ShowPreview()
    {
        IsPreviewVisible = true;
        SetPreviewVisibilityHandler?.Invoke(true);
    }

    [RelayCommand]
    private void HidePreview()
    {
        IsPreviewVisible = false;
        SetPreviewVisibilityHandler?.Invoke(false);
    }
}
