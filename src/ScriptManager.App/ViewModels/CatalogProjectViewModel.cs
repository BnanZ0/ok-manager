using Avalonia.Media.Imaging;
using ScriptManager.App.Services;
using ScriptManager.Core.Models;

namespace ScriptManager.App.ViewModels;

/// <summary>A project from the catalog (scripts/*.json) shown in the "add project" picker.</summary>
public sealed class CatalogProjectViewModel
{
    public CatalogProjectViewModel(ScriptManifest manifest, bool isGameDetected = false, bool gameAlreadyHasApp = false)
    {
        Manifest = manifest;
        IsGameDetected = isGameDetected;
        GameAlreadyHasApp = gameAlreadyHasApp;
    }

    public ScriptManifest Manifest { get; }
    public bool IsGameDetected { get; }
    public bool GameAlreadyHasApp { get; }
    public string? BadgeText => GameAlreadyHasApp
        ? "该游戏已有项目"
        : IsGameDetected
            ? "已检测到游戏"
            : null;
    public bool HasBadge => !string.IsNullOrEmpty(BadgeText);
    public string Name => Manifest.Name;
    public Bitmap? Icon => ProjectIcons.Load(Manifest.IconPath);
    public bool HasIcon => Icon is not null;
    public string Description => Manifest.Description;
    public string SourceSummary => "可选来源: " + string.Join(" / ",
        Manifest.GetDownloadSources().Select(s => SourceOptionViewModel.ShortName(s.Type)).Append("本地安装")
            .Concat(Manifest.IsOkScript ? new[] { "Git Clone" } : Array.Empty<string>()));
}
