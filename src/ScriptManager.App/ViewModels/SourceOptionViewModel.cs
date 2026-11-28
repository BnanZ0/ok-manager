using ScriptManager.Core.Models;

namespace ScriptManager.App.ViewModels;

/// <summary>One choice in the "where does this project come from" step of adding a project.</summary>
public sealed class SourceOptionViewModel
{
    public SourceOptionViewModel(DownloadSourceType type, DownloadSource? source)
    {
        Type = type;
        Source = source;
    }

    public DownloadSourceType Type { get; }
    public DownloadSource? Source { get; }

    public string Title => Type switch
    {
        DownloadSourceType.MirrorChyan => "从 Mirror酱 下载",
        DownloadSourceType.GitHubRelease => "从 GitHub 下载",
        DownloadSourceType.DirectUrl => "从直链下载",
        _ => "使用本地已有安装"
    };

    public string Description => Type switch
    {
        DownloadSourceType.MirrorChyan => "国内高速下载，支持在线更新，需要 Mirror酱 CDK。",
        DownloadSourceType.GitHubRelease => $"从 GitHub Releases（{Source?.Repo}）免费下载，国内网络可能较慢。",
        DownloadSourceType.DirectUrl => Source?.DirectUrl ?? string.Empty,
        _ => "选择电脑上已安装的文件夹，不下载、不在线更新。"
    };

    public string ActionText => Type == DownloadSourceType.Local ? "选择文件夹" : "添加并下载";

    public static string ShortName(DownloadSourceType type) => type switch
    {
        DownloadSourceType.MirrorChyan => "Mirror酱",
        DownloadSourceType.GitHubRelease => "GitHub",
        DownloadSourceType.DirectUrl => "直链",
        _ => "本地"
    };
}
