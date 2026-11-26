using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitMirror.Core;

namespace GitMirror.Ui.ViewModels;

/// <summary>文件变化清单的一行。</summary>
public sealed class FileChangeRow
{
    public FileChangeRow(FileChange change)
    {
        var kind = change.Status.Length > 0 ? change.Status[0] : ' ';
        Tag = kind switch { 'A' => "add", 'D' => "del", 'M' => "mod", 'R' => "ren", 'C' => "ren", _ => "oth" };
        Label = change.Status.Length == 0 ? "" : kind switch
        {
            'A' => "新增", 'D' => "删除", 'M' => "修改", 'R' => "改名", 'C' => "复制", 'T' => "类型变",
            _ => change.Status,
        };
        Text = change.OldPath is null ? change.Path : $"{change.OldPath} → {change.Path}";
    }

    /// <summary>读屏 / UIA 读的就是它（列表项默认拿 ToString 当名称）。</summary>
    public override string ToString() => (Label.Length > 0 ? Label + " " : "") + Text;

    /// <summary>样式着色用：add / del / mod / ren / oth。</summary>
    public string Tag { get; }

    /// <summary>中文状态；新分支列的是它自己的全部文件，没有状态。</summary>
    public string Label { get; }

    public string Text { get; }
}

/// <summary>提交记录的一行。</summary>
public sealed class CommitRow
{
    public CommitRow(CommitInfo info) => Info = info;

    public CommitInfo Info { get; }
    public string Hash => Info.Hash;
    public string Time => Info.Time;
    public string Author => Info.Author;
    public string Subject => Info.Subject;
    public string Side => Info.GitLabSide ? "GitLab 独有" : "上游";
    public string Tag => Info.GitLabSide ? "gl" : "up";

    /// <summary>读屏 / UIA 读的就是它（列表项默认拿 ToString 当名称）。</summary>
    public override string ToString() => $"{Side} {Hash} {Time} {Author} {Subject}";
}

/// <summary>更新日志窗口左侧的一个分支。</summary>
public sealed class BranchChangeViewModel
{
    public required BranchChangeLog Model { get; init; }
    public string Name => Model.Change.ShortName;
    public string KindText => Model.KindText;

    public string CommitsText => Model.GitLabOnlyCommits > 0
        ? $"{Model.CommitTotal} 个提交（GitLab 独有 {Model.GitLabOnlyCommits} 个）"
        : $"{Model.CommitTotal} 个提交";

    public string FilesText => Model.Change.Stats is { } stats ? stats.Brief : $"{Model.FileTotal} 个文件";

    /// <summary>疑似上游已清库（原有文件几乎都没了）。</summary>
    public bool Wipe => Model.Change.Stats?.WipeSuspect == true;
    public string WipeText => Model.Change.Stats?.WipeText ?? "";

    /// <summary>悬停看完整说明。</summary>
    public string Tip => $"{Name}：{KindText} · {CommitsText} · {FilesText}" + (Wipe ? Environment.NewLine + "⚠ " + WipeText : "");
}

/// <summary>
/// 「更新日志」窗口：会同步过去哪些提交、文件怎么变、上游现在还有哪些文件。
/// 只读本机缓存，不改 GitLab；看着不该同步（比如上游删库只剩一个说明文件）就不要点同步。
/// </summary>
public partial class ChangeLogViewModel : ObservableObject
{
    /// <summary>筛选后最多往列表里放的行数（大仓库的文件清单可能上万行）。</summary>
    private const int MaxListed = 2000;

    private readonly CancellationTokenSource _cancel = new();

    public ChangeLog Model { get; }

    /// <summary>发起这次整理的任务（导出文件时按它找站点、项目和缓存目录）。</summary>
    public SyncJob Job { get; }

    /// <summary>把文字放进剪贴板（窗口注入；复制按钮用）。</summary>
    public Func<string, Task>? CopyToClipboard { get; set; }

    public ObservableCollection<BranchChangeViewModel> Branches { get; } = [];
    public ObservableCollection<CommitRow> Commits { get; } = [];
    public ObservableCollection<FileChangeRow> Files { get; } = [];
    public ObservableCollection<string> UpstreamFiles { get; } = [];

    [ObservableProperty]
    private BranchChangeViewModel? _selBranch;

    [ObservableProperty]
    private string _fileFilter = "";

    [ObservableProperty]
    private string _exportStatus = "";

    [ObservableProperty]
    private bool _exporting;

    // 数据用构造参数给：required 属性要等对象初始化器跑完才有值，构造函数体里读不到
    public ChangeLogViewModel(ChangeLog model, SyncJob job)
    {
        Model = model;
        Job = job;
        foreach (var branch in model.Branches.OrderByDescending(b => b.Wipe).ThenByDescending(b => b.Change.Stats?.ChangedFiles ?? 0))
            Branches.Add(new BranchChangeViewModel { Model = branch });
        // 默认选中上游的默认分支：它是 GitLab 项目页面上展示的那一份，最值得先看
        SelBranch = Branches.FirstOrDefault(b => b.Name == model.DefaultBranch) ?? Branches.FirstOrDefault();
        NoteText = BuildNote();
        // 没有有变化的分支时 SelBranch 不会触发变化，文件清单得在这里先装一次
        RefreshFiles();
        // 没有变化就直接看"上游现在有哪些文件"（提交记录与文件变化两个页签是空的）
        TabIndex = Branches.Count == 0 ? 2 : 0;
    }

    /// <summary>右侧默认停在哪个页签：0 提交记录 / 1 文件变化 / 2 上游现有文件。</summary>
    [ObservableProperty]
    private int _tabIndex;

    public string UrlsText => $"上游 {Model.UpstreamUrl}    →    GitLab {Model.GitLabWebUrl}";

    /// <summary>上方提示：清库预警 / 试推比对的局限 / 没有变化。</summary>
    public string NoteText { get; }

    public bool HasNote => NoteText.Length > 0;

    /// <summary>提示是不是警告（着色用）。</summary>
    public bool NoteIsWarning => Model.Branches.Any(b => b.Wipe);

    private string BuildNote()
    {
        var lines = new List<string>();
        var wiped = Model.Branches.Where(b => b.Wipe).Select(b => b.Change.ShortName).ToList();
        if (wiped.Count > 0)
            lines.Add($"⚠ {string.Join("、", wiped)} 疑似上游已清库：原有的文件几乎都没了。同步过去之后 GitLab 项目里这些文件也会消失"
                      + "（历史里的旧提交还在，但项目页面只剩说明文件）。同步前请先确认有没有必要。");
        if (Model.PushOnly)
            lines.Add("令牌读不了 GitLab 仓库：提交只列了上游分支最近的一部分，不是精确的待同步清单。站点设置里给令牌加上 Code: Download 就能逐项比对。");
        if (Model.Branches.Count == 0)
            lines.Add("与上游一致，没有需要同步的变化。");
        return string.Join(Environment.NewLine, lines);
    }

    public string CommitsHeader
    {
        get
        {
            if (SelBranch is not { } branch) return "提交记录";
            var shown = Commits.Count(c => !c.Info.GitLabSide);
            return $"提交记录（{shown}{(branch.Model.CommitTotal > shown ? $"，共 {branch.Model.CommitTotal}" : "")}）";
        }
    }

    public string FilesHeader => SelBranch is { } branch
        ? $"文件变化（{Files.Count}{(branch.Model.FileTotal > Files.Count && FileFilter.Length == 0 ? $"，共 {branch.Model.FileTotal}" : "")}）"
        : "文件变化";

    public string UpstreamHeader =>
        $"上游现有文件（{UpstreamFiles.Count}{(Model.UpstreamFileTotal > UpstreamFiles.Count ? $"，共 {Model.UpstreamFileTotal}" : "")}）";

    /// <summary>在 GitHub 网页上对比这个分支的旧提交与新提交（上游不是 GitHub 或没有旧提交时为空）。</summary>
    public string? CompareUrl { get; private set; }

    public bool HasCompare => CompareUrl is not null;

    public bool CanExport => Model.DefaultBranchOid.Length > 0;

    public string ExportTip => CanExport
        ? $"把上游 {Model.DefaultBranch} 分支当前的文件导出到本机文件夹并用资源管理器打开（Git LFS 大文件导出的是指针）。"
        : "没有可导出的上游提交";

    partial void OnSelBranchChanged(BranchChangeViewModel? value)
    {
        Commits.Clear();
        // 先列会同步过去的提交，再列 GitLab 一侧独有的（分叉分支强制覆盖会丢掉它们）
        foreach (var commit in value?.Model.Commits ?? [])
            Commits.Add(new CommitRow(commit));
        OnPropertyChanged(nameof(CommitsHeader));

        var change = value?.Model.Change;
        CompareUrl = change is { OldOid: { Length: > 0 } old, Kind: RefChangeKind.FastForward or RefChangeKind.Diverged }
                     && UrlTools.IsGitHub(Model.UpstreamUrl)
            ? $"{Model.UpstreamUrl}/compare/{old}...{change.NewOid}"
            : null;
        OnPropertyChanged(nameof(CompareUrl));
        OnPropertyChanged(nameof(HasCompare));
        RefreshFiles();
    }

    partial void OnFileFilterChanged(string value) => RefreshFiles();

    private void RefreshFiles()
    {
        var filter = FileFilter.Trim();
        Files.Clear();
        if (SelBranch is { } branch)
        {
            foreach (var change in branch.Model.Files)
            {
                if (filter.Length > 0 && !change.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                     && !(change.OldPath?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)) continue;
                if (Files.Count >= MaxListed) break;
                Files.Add(new FileChangeRow(change));
            }
        }
        OnPropertyChanged(nameof(FilesHeader));

        UpstreamFiles.Clear();
        foreach (var path in Model.UpstreamFiles)
        {
            if (filter.Length > 0 && !path.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            if (UpstreamFiles.Count >= MaxListed) break;
            UpstreamFiles.Add(path);
        }
        OnPropertyChanged(nameof(UpstreamHeader));
    }

    /// <summary>窗口关掉时取消还在进行的导出。</summary>
    public void Cancel() => _cancel.Cancel();

    [RelayCommand]
    private void OpenUpstream() => Open(Model.UpstreamUrl);

    [RelayCommand]
    private void OpenGitLab() => Open(Model.GitLabWebUrl);

    [RelayCommand]
    private void OpenCompare()
    {
        if (CompareUrl is { } url) Open(url);
    }

    [RelayCommand]
    private async Task Export()
    {
        if (!CanExport) return;
        Exporting = true;
        ExportStatus = "正在导出…";
        try
        {
            var job = Job;
            var oid = Model.DefaultBranchOid;
            var dir = await Task.Run(() => GitMirrorRuntime.ExportAsync(job, oid,
                (stage, _) => Dispatcher.UIThread.Post(() => ExportStatus = stage + "…"), _cancel.Token));
            ExportStatus = "已导出到 " + dir;
            Open(dir);
        }
        catch (OperationCanceledException)
        {
            ExportStatus = "导出已取消";
        }
        catch (Exception ex)
        {
            var breakAt = ex.Message.IndexOf('\n');
            ExportStatus = "✘ 导出失败：" + (breakAt < 0 ? ex.Message : ex.Message[..breakAt]);
        }
        finally
        {
            Exporting = false;
        }
    }

    [RelayCommand]
    private async Task Copy()
    {
        if (CopyToClipboard is not { } copy) return;
        var sb = new StringBuilder();
        sb.AppendLine($"更新日志 {Model.ProjectPath}    {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"上游 {Model.UpstreamUrl} → GitLab {Model.GitLabWebUrl}");
        if (NoteText.Length > 0) sb.AppendLine(NoteText);
        foreach (var branch in Branches)
        {
            sb.AppendLine();
            sb.AppendLine($"■ {branch.Name}：{branch.KindText} · {branch.CommitsText} · {branch.FilesText}"
                          + (branch.Wipe ? $"    ⚠ {branch.WipeText}" : ""));
            foreach (var commit in branch.Model.Commits)
                sb.AppendLine($"   {commit.Hash}  {commit.Time}  {commit.Author}  {commit.Subject}{(commit.GitLabSide ? "    （GitLab 独有）" : "")}");
            foreach (var change in branch.Model.Files.Take(500))
                sb.AppendLine($"   {change.Status,-4} {(change.OldPath is null ? change.Path : change.OldPath + " → " + change.Path)}");
        }
        await copy(sb.ToString());
    }

    private static void Open(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!UrlTools.IsHttp(path) && !Directory.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine("打开失败：" + ex.Message);
        }
    }
}
