using Avalonia.Media.Imaging;
using ScriptManager.App.Services;
using ScriptManager.Core.Localization;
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
        ? Loc.Get("Scripts_CatalogBadgeGameHasApp")
        : IsGameDetected
            ? Loc.Get("Scripts_CatalogBadgeGameDetected")
            : null;
    public bool HasBadge => !string.IsNullOrEmpty(BadgeText);
    public string Name => Manifest.GetLocalizedName();
    public Bitmap? Icon => ProjectIcons.Load(Manifest.IconPath);
    public bool HasIcon => Icon is not null;
    public string Description => Manifest.GetLocalizedDescription();
    public string SourceSummary => Loc.Format("Scripts_CatalogSourcesPrefix", string.Join(" / ",
        Manifest.GetDownloadSources().Select(s => SourceOptionViewModel.ShortName(s.Type)).Append(Loc.Get("Scripts_CatalogLocalInstall"))
            .Concat(Manifest.IsOkScript ? new[] { Loc.Get("Source_Short_GitCheckout") } : Array.Empty<string>())));

    public bool MatchesSearch(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
            return true;

        foreach (var term in terms)
        {
            var matched =
                Manifest.Id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                Manifest.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                Manifest.Description.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                SourceSummary.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (Manifest.NameI18n?.Values.Any(v => v.Contains(term, StringComparison.OrdinalIgnoreCase)) ?? false) ||
                (Manifest.DescriptionI18n?.Values.Any(v => v.Contains(term, StringComparison.OrdinalIgnoreCase)) ?? false);

            if (!matched)
                return false;
        }

        return true;
    }
}
