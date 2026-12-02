using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.App.ViewModels;

/// <summary>One choice in the "where does this project come from" step of adding a project.</summary>
public sealed class SourceOptionViewModel
{
    public SourceOptionViewModel(DownloadSourceType type, DownloadSource? source, bool isOkScript = false)
    {
        Type = type;
        Source = source;
        _isOkScript = isOkScript;
    }

    /// <summary>ok-script packages (pyappify) update incrementally with git; other packages are downloaded again.</summary>
    private readonly bool _isOkScript;

    public DownloadSourceType Type { get; }
    public DownloadSource? Source { get; }

    public string Title => Type switch
    {
        DownloadSourceType.MirrorChyan => Loc.Get("Source_Title_MirrorChyan"),
        DownloadSourceType.GitHubRelease => Loc.Get("Source_Title_GitHub"),
        DownloadSourceType.DirectUrl => Loc.Get("Source_Title_DirectUrl"),
        DownloadSourceType.GitCheckout => Loc.Get("Source_Title_GitCheckout"),
        _ => Loc.Get("Source_Title_Local")
    };

    public string Description => Type switch
    {
        DownloadSourceType.MirrorChyan => Loc.Get("Source_Desc_MirrorChyan"),
        DownloadSourceType.GitHubRelease => _isOkScript
            ? Loc.Format("Source_Desc_GitHub_OkScript", Source?.Repo)
            : Loc.Format("Source_Desc_GitHub_Other", Source?.Repo),
        DownloadSourceType.DirectUrl => Source?.DirectUrl ?? string.Empty,
        DownloadSourceType.GitCheckout => Loc.Get("Source_Desc_GitCheckout"),
        _ => Loc.Get("Source_Desc_Local")
    };

    public string ActionText => Type switch
    {
        DownloadSourceType.Local => Loc.Get("Source_Action_Local"),
        DownloadSourceType.GitCheckout => Loc.Get("Source_Action_GitCheckout"),
        _ => Loc.Get("Source_Action_Download")
    };

    public static string ShortName(DownloadSourceType type) => type switch
    {
        DownloadSourceType.MirrorChyan => Loc.Get("Source_Short_MirrorChyan"),
        DownloadSourceType.GitHubRelease => Loc.Get("Source_Short_GitHub"),
        DownloadSourceType.DirectUrl => Loc.Get("Source_Short_DirectUrl"),
        DownloadSourceType.GitCheckout => Loc.Get("Source_Short_GitCheckout"),
        _ => Loc.Get("Source_Short_Local")
    };
}
