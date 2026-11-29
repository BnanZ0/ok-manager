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
        DownloadSourceType.MirrorChyan => "从 Mirror酱 下载",
        DownloadSourceType.GitHubRelease => "从 GitHub 下载",
        DownloadSourceType.DirectUrl => "从直链下载",
        DownloadSourceType.GitCheckout => "使用本地 Git Clone",
        _ => "使用本地已有安装"
    };

    public string Description => Type switch
    {
        DownloadSourceType.MirrorChyan => "国内高速下载，支持在线更新，需要 Mirror酱 CDK。",
        DownloadSourceType.GitHubRelease => _isOkScript
            ? $"从 GitHub Releases（{Source?.Repo}）免费下载完整安装包，之后通过 git 增量更新。"
            : $"从 GitHub Releases（{Source?.Repo}）免费下载完整安装包，更新时重新下载。",
        DownloadSourceType.DirectUrl => Source?.DirectUrl ?? string.Empty,
        DownloadSourceType.GitCheckout => "选择 git clone 下来的源码仓库，用 git 拉取更新、pip 安装依赖（需要 Git 和 Python）。",
        _ => "选择电脑上已安装的文件夹（如解压的安装包），不下载、不在线更新。"
    };

    public string ActionText => Type switch
    {
        DownloadSourceType.Local => "选择文件夹",
        DownloadSourceType.GitCheckout => "选择仓库",
        _ => "添加并下载"
    };

    public static string ShortName(DownloadSourceType type) => type switch
    {
        DownloadSourceType.MirrorChyan => "Mirror酱",
        DownloadSourceType.GitHubRelease => "GitHub",
        DownloadSourceType.DirectUrl => "直链",
        DownloadSourceType.GitCheckout => "Git Clone",
        _ => "本地"
    };
}
