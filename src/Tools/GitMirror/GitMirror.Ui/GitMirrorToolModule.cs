using Avalonia.Controls;
using GitMirror.Core;
using GitMirror.Ui.ViewModels;
using GitMirror.Ui.Views;
using Toolkit.Shell;

namespace GitMirror.Ui;

/// <summary>仓库同步工具模块：刷新 GitLab 从 GitHub 导入的项目（本机中转 / GitLab 原生拉取镜像）。</summary>
public sealed class GitMirrorToolModule : ToolModule
{
    /// <summary>工具显示名（统一日志来源标记）。</summary>
    public const string ToolTitle = "仓库同步";

    public override string Id => "gitmirror";
    public override string Title => ToolTitle;
    public override string Glyph => "🔄";
    public override ToolGroup Group => ToolGroup.Dev;

    public override string Description =>
        "刷新 GitLab 从 GitHub 导入的项目：检索项目并自动识别导入源，点「刷新」把 GitHub 最新分支与标签同步到 GitLab（本机中转 / 原生镜像）。";

    public override UserControl CreateView() => new GitMirrorView { DataContext = new GitMirrorViewModel(Host) };
}
