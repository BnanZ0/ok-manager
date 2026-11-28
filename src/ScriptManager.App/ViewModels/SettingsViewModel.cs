using System.Diagnostics;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed record ThemeOption(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Global settings page: theme and the MirrorChyan CDK shared by all projects.</summary>
public partial class SettingsViewModel : ViewModelBase
{
    public static readonly IReadOnlyList<ThemeOption> ThemeOptions = new[]
    {
        new ThemeOption("Default", "跟随系统"),
        new ThemeOption("Dark", "深色"),
        new ThemeOption("Light", "浅色")
    };

    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;

    public SettingsViewModel(StateStoreService stateStore, AppState appState)
    {
        _stateStore = stateStore;
        _appState = appState;
        _selectedTheme = ThemeOptions.FirstOrDefault(t => t.Key == appState.ThemePreference) ?? ThemeOptions[0];
        ApplyTheme(_selectedTheme.Key);
        Reload();
    }

    public IReadOnlyList<ThemeOption> Themes => ThemeOptions;

    [ObservableProperty]
    private ThemeOption _selectedTheme;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCdkCommand))]
    private string _cdkInput = string.Empty;

    [ObservableProperty]
    private string _cdkStatus = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCdkCommand))]
    private bool _hasCdk;

    /// <summary>Re-reads saved values (the CDK can also be entered while adding a project).</summary>
    public void Reload()
    {
        CdkInput = _appState.MirrorChyanCdk ?? string.Empty;
        HasCdk = !string.IsNullOrWhiteSpace(_appState.MirrorChyanCdk);
        CdkStatus = HasCdk ? "已设置 CDK。" : "尚未设置 CDK。";
    }

    async partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (value is null) return;
        ApplyTheme(value.Key);
        if (_appState.ThemePreference == value.Key) return;
        _appState.ThemePreference = value.Key;
        await _stateStore.SaveAsync(_appState);
    }

    private bool CanSaveCdk() => !string.IsNullOrWhiteSpace(CdkInput);

    [RelayCommand(CanExecute = nameof(CanSaveCdk))]
    private async Task SaveCdkAsync()
    {
        _appState.MirrorChyanCdk = CdkInput.Trim();
        await _stateStore.SaveAsync(_appState);
        HasCdk = true;
        CdkStatus = "CDK 已保存。";
    }

    [RelayCommand(CanExecute = nameof(HasCdk))]
    private async Task ClearCdkAsync()
    {
        _appState.MirrorChyanCdk = null;
        await _stateStore.SaveAsync(_appState);
        CdkInput = string.Empty;
        HasCdk = false;
        CdkStatus = "CDK 已清除。";
    }

    [RelayCommand]
    private void OpenMirrorChyanSite()
    {
        Process.Start(new ProcessStartInfo("https://mirrorchyan.com") { UseShellExecute = true });
    }

    public static void ApplyTheme(string preference)
    {
        if (Application.Current is null) return;
        Application.Current.RequestedThemeVariant = preference switch
        {
            "Dark" => ThemeVariant.Dark,
            "Light" => ThemeVariant.Light,
            _ => ThemeVariant.Default
        };
    }
}
