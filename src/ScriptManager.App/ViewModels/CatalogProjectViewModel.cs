using Avalonia.Media.Imaging;
using ScriptManager.App.Services;
using ScriptManager.Core.Models;

namespace ScriptManager.App.ViewModels;

/// <summary>A project from the catalog (scripts/*.json) shown in the "add project" picker.</summary>
public sealed class CatalogProjectViewModel
{
    public CatalogProjectViewModel(ScriptManifest manifest)
    {
        Manifest = manifest;
    }

    public ScriptManifest Manifest { get; }
    public string Name => Manifest.Name;
    public Bitmap? Icon => ProjectIcons.Load(Manifest.IconPath);
    public bool HasIcon => Icon is not null;
    public string Description => Manifest.Description;
    public string SourceSummary => "可选来源: " + string.Join(" / ",
        Manifest.GetDownloadSources().Select(s => SourceOptionViewModel.ShortName(s.Type)).Append("本地安装")
            .Concat(Manifest.IsOkScript ? new[] { "Git Clone" } : Array.Empty<string>()));
}
