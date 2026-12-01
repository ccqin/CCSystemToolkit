using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitMirror.Core;
using GitMirror.Ui.Views;
using Toolkit.Shell;

namespace GitMirror.Ui.ViewModels;

/// <summary>视图 XAML 用的小转换器。</summary>
public static class Converters
{
    /// <summary>集合数量 → 是否为空。</summary>
    public static readonly FuncValueConverter<int, bool> CountIsZero =
        new(c => c == 0);

    /// <summary>字符串非空 → 可见。</summary>
    public static readonly FuncValueConverter<string?, bool> StringNotNullOrEmpty =
        new(s => !string.IsNullOrEmpty(s));
}

/// <summary>站点行 VM。</summary>
public partial class SiteRowViewModel : ObservableObject
{
    public required GitMirrorSite Model { get; init; }

    public string Name => Model.Name;
    public string Display => $"{Model.Name}（{UrlTools.HostOf(Model.BaseUrl) ?? Model.BaseUrl}）";
    public string EngineText => GitMirrorSite.EngineText(Model.Engine);
}

/// <summary>同步记录行 VM。</summary>
public partial class LogItemViewModel : ObservableObject
{
    public required GitMirrorLogItem Model { get; init; }
    public string TimeText => Model.TimeText;
    public string Tag => Model.Tag;
    public string KindText => Model.KindText;
    public string Message => Model.Message;

    /// <summary>悬停看全文：时间、类别、摘要，有明细时带上明细。</summary>
    public string Tip => Model.FullText;
}

/// <summary>项目行 VM：上游地址（已脱敏）+ 同步状态。</summary>
public partial class ProjectRowViewModel : ObservableObject
{
    public required GitLabProject Model { get; init; }

    public int ProjectId => Model.Id;
    public string ProjectPath => Model.PathWithNamespace;
    public string DefaultBranch => Model.DefaultBranch;
    public string AccessText => Model.AccessLevelText;
    public string LastActivityText => Model.LastActivityAt?.ToString("MM-dd HH:mm") ?? "";

    /// <summary>上游地址（不含凭据）。</summary>
    [ObservableProperty]
    private string _upstreamUrl = "";

    [ObservableProperty]
    private UpstreamSource _upstreamSource;

    /// <summary>同步状态标签（样式着色：Idle / Queued / Running / Ok / Warn / Error）。</summary>
    [ObservableProperty]
    private string _syncTag = "Idle";

    /// <summary>行内短状态。</summary>
    [ObservableProperty]
    private string _syncText = "";

    /// <summary>悬停看完整摘要与明细。</summary>
    [ObservableProperty]
    private string _syncTip = "";

    public string UpstreamDisplay => UrlTools.TrimDotGit(UpstreamUrl);
    public bool HasUpstream => UpstreamUrl.Length > 0;

    /// <summary>能在浏览器里打开的上游网页地址（ssh 写法换成 https）；不是网页地址（本地路径等）时为 null。</summary>
    public string? UpstreamWebUrl => UrlTools.ToWebUrl(UpstreamUrl);

    /// <summary>上游地址是链接：表格里点一下在浏览器里打开。</summary>
    public bool HasUpstreamLink => UpstreamWebUrl is not null;

    /// <summary>上游不是网页地址（本地路径等）：表格里按普通文字显示，不画成链接。</summary>
    public bool UpstreamNotWeb => UpstreamUrl.Length > 0 && UpstreamWebUrl is null;

    /// <summary>上游地址的悬停提示。</summary>
    public string UpstreamTip => UpstreamWebUrl is { } web
        ? $"在浏览器里打开上游：{web}"
        : UpstreamNotWeb ? $"上游地址：{UpstreamDisplay}（不是网页地址，没法在浏览器里打开）" : "";

    public string BadgeText => Model.Mirror
        ? "GitLab 镜像"
        : UrlTools.IsGitHub(UpstreamUrl) ? "GitHub" : UrlTools.HostOf(UpstreamUrl) ?? "";

    public string BadgeTag => Model.Mirror ? "mirror" : UrlTools.IsGitHub(UpstreamUrl) ? "github" : "";

    public string UpstreamSourceText => UpstreamSource switch
    {
        UpstreamSource.ImportUrl => "GitLab 导入源",
        UpstreamSource.Description => "项目描述 origin",
        UpstreamSource.Override => "手工覆盖",
        UpstreamSource.Template => "模板推测",
        _ => "",
    };

    partial void OnUpstreamUrlChanged(string value)
    {
        OnPropertyChanged(nameof(UpstreamDisplay));
        OnPropertyChanged(nameof(HasUpstream));
        OnPropertyChanged(nameof(UpstreamWebUrl));
        OnPropertyChanged(nameof(HasUpstreamLink));
        OnPropertyChanged(nameof(UpstreamNotWeb));
        OnPropertyChanged(nameof(UpstreamTip));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(BadgeTag));
    }

    partial void OnUpstreamSourceChanged(UpstreamSource value) => OnPropertyChanged(nameof(UpstreamSourceText));

    public void SetQueued()
    {
        SyncTag = "Queued";
        SyncText = "排队中";
        SyncTip = "等待前面的任务完成";
    }

    public void SetRunning(int? percent)
    {
        SyncTag = "Running";
        SyncText = percent is { } p ? $"同步中 {p}%" : "同步中…";
        SyncTip = "同步进行中，阶段见底部状态栏";
    }

    /// <summary>按任务结果刷新行状态（null = 没有结果）。</summary>
    public void ApplyOutcome(SyncResult? result)
    {
        if (result is null)
        {
            SyncTag = "Idle";
            SyncText = "";
            SyncTip = "";
            return;
        }
        SyncTag = result.Preview || result.Canceled ? "Idle"
            : result.Summary.StartsWith('✘') ? "Error"
            : result.Summary.StartsWith('△') ? "Warn"
            : "Ok";
        SyncText = result.Preview ? "已预览"
            : result.Canceled ? "已取消"
            : Shorten(result.Summary, 56);
        SyncTip = result.Summary + (result.Detail.Length > 0 ? Environment.NewLine + Environment.NewLine + result.Detail : "");
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary>
/// 仓库同步主 VM：GitLab 站点 + 项目列表（自动识别上游）+ 选中项目的同步操作 + 同步记录。
/// 同步任务由 <see cref="GitMirrorRuntime"/>（进程级单例）串行执行，切换视图不中断；本类只负责把事件调度到界面线程。
/// </summary>
public partial class GitMirrorViewModel : ObservableObject
{
    private const int MaxItems = 1000;
    private static readonly Brush OkBrush = new SolidColorBrush(Color.Parse("#107C10"));
    private static readonly Brush BadBrush = new SolidColorBrush(Color.Parse("#D13438"));
    private static readonly Brush IdleBrush = new SolidColorBrush(Color.Parse("#8A8A8A"));

    private readonly IToolHost _host;
    private readonly GitMirrorRuntime _rt = GitMirrorRuntime.Instance;
    private bool _detached;

    /// <summary>等待用户确认破坏性操作（强制覆盖 / 删除）的任务；点「确认继续」时用它重新入队。</summary>
    private SyncJob? _pendingJob;

    /// <summary>项目列表当前对应的站点（站点列表重建时避免重复拉取项目）。</summary>
    private string? _loadedSiteId;
    private string? _loadedBaseUrl;

    public static readonly IReadOnlyList<string> Filters = ["全部项目", "URL 导入的项目", "已识别上游"];

    /// <summary>宿主窗口（弹窗/剪贴板用，视图注入）。</summary>
    public Window? Owner { get; set; }

    public ObservableCollection<SiteRowViewModel> Sites { get; } = [];
    public ObservableCollection<ProjectRowViewModel> Projects { get; } = [];

    /// <summary>项目表的过滤视图（搜索 + 筛选；DataGrid 排序也走它）。</summary>
    public DataGridCollectionView View { get; }

    public ObservableCollection<LogItemViewModel> Items { get; } = [];

    [ObservableProperty]
    private SiteRowViewModel? _siteSel;

    [ObservableProperty]
    private ProjectRowViewModel? _sel;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private int _filterIndex;

    /// <summary>检索项目期间遮罩。</summary>
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "选择 GitLab 站点后自动检索项目；点项目行的「刷新」把 GitHub 最新代码同步到 GitLab。";

    [ObservableProperty]
    private string _siteInfoText = "";

    [ObservableProperty]
    private string _gitInfoText = "git：检测中…";

    [ObservableProperty]
    private string _gitInfoTip = "";

    [ObservableProperty]
    private Brush _gitInfoBrush = IdleBrush;

    /// <summary>选中项目的上游地址输入框（可改写后保存）。</summary>
    [ObservableProperty]
    private string _upstreamInput = "";

    [ObservableProperty]
    private bool _force;

    [ObservableProperty]
    private bool _prune;

    /// <summary>结果区文本（最近一次预览/同步）。</summary>
    [ObservableProperty]
    private string _resultText = "选中项目后点「预览差异」看会推什么，或直接点「刷新 / 开始同步」。";

    /// <summary>有等待确认的强制覆盖 / 删除。</summary>
    [ObservableProperty]
    private bool _hasPending;

    /// <summary>同步记录页的统计。</summary>
    [ObservableProperty]
    private string _statsText = "0 条";

    /// <summary>项目表为空时的居中提示（具体怎么做看状态行）。</summary>
    public string EmptyHintText => SiteSel is null ? "暂无项目：先新增 GitLab 站点" : "没有符合条件的项目";

    public GitMirrorViewModel(IToolHost host)
    {
        _host = host;
        View = new DataGridCollectionView(Projects) { Filter = o => o is ProjectRowViewModel row && Matches(row) };
        foreach (var item in _rt.SnapshotHistory())
            Items.Add(new LogItemViewModel { Model = item });
        RefreshStats();
        ReloadSites();

        _rt.ProgressChanged += OnProgress;
        _rt.JobCompleted += OnCompleted;
        _rt.AnalyzeCompleted += OnAnalyzeCompleted;
        _rt.QueueChanged += OnQueueChanged;
        _rt.HistoryAdded += OnHistoryAdded;
        GitMirrorSiteStore.Changed += OnStoreChanged;

        _ = Task.Run(RefreshGitInfo);   // 探测 git 要起进程，放后台
    }

    /// <summary>视图脱离时退订（运行时任务继续）。</summary>
    public void Detach()
    {
        if (_detached) return;
        _detached = true;
        _rt.ProgressChanged -= OnProgress;
        _rt.JobCompleted -= OnCompleted;
        _rt.AnalyzeCompleted -= OnAnalyzeCompleted;
        _rt.QueueChanged -= OnQueueChanged;
        _rt.HistoryAdded -= OnHistoryAdded;
        GitMirrorSiteStore.Changed -= OnStoreChanged;
    }

    /// <summary>只进宿主的统一日志（任务结果走这条：运行时已经把结果记进同步记录了）。</summary>
    private void Log(string message) => _host.Log(GitMirrorToolModule.ToolTitle, message);

    /// <summary>记一条操作说明：统一日志与「同步记录」里都有，重启后还能在记录里看到做过什么。</summary>
    public void Note(string message)
    {
        Log(message);
        _rt.AddNote(message);
    }

    private ProjectRowViewModel? Find(int projectId) => Projects.FirstOrDefault(r => r.ProjectId == projectId);

    // ===== 站点 =====

    /// <summary>正在重建站点下拉列表（这期间下拉框回写的选中项变化一律忽略）。</summary>
    private bool _rebuildingSites;

    private void ReloadSites()
    {
        SiteRowViewModel? selected;
        var keep = SiteSel?.Model.Id;
        _rebuildingSites = true;
        try
        {
            // 列表清空的瞬间 ComboBox 会把 SelectedItem 回写成 null：放行的话会被当成"换了站点"，
            // 把选中项目清掉并从 GitLab 重拉整个列表。所以重建期间忽略，重建完再按原站点赋值。
            Sites.Clear();
            foreach (var s in GitMirrorSiteStore.Sites)
                Sites.Add(new SiteRowViewModel { Model = s });
            selected = Sites.FirstOrDefault(s => s.Model.Id == keep) ?? Sites.FirstOrDefault();
        }
        finally
        {
            _rebuildingSites = false;
        }
        SiteSel = selected;
        if (selected is null)
            StatusText = "还没有 GitLab 站点：点「＋ 新增」填站点根地址和访问令牌（经典令牌勾 api；精细权限令牌要 Project: Read 和 Code: Push，详见弹窗里的权限说明），之后会自动检索项目。";
    }

    private void OnStoreChanged() => Dispatcher.UIThread.Post(() => { if (!_detached) ReloadSites(); });

    partial void OnSiteSelChanged(SiteRowViewModel? value)
    {
        if (_rebuildingSites) return;
        SiteInfoText = value is null ? "" : $"{GitMirrorSite.EngineText(value.Model.Engine)} · {GitMirrorSite.TransportText(value.Model.PushTransport)} · {(value.Model.IgnoreTlsErrors ? "忽略证书校验" : "校验证书")}";
        OnPropertyChanged(nameof(EmptyHintText));
        var sameSite = value is not null && value.Model.Id == _loadedSiteId && value.Model.BaseUrl == _loadedBaseUrl;
        if (sameSite) return;   // 还是同一站点（只是编辑了站点设置 / 保存了上游地址）：项目列表、选中项、勾选都保持
        _loadedBaseUrl = value?.Model.BaseUrl;
        _loadedSiteId = value?.Model.Id;
        Force = value?.Model.ForceByDefault ?? false;
        Prune = value?.Model.PruneByDefault ?? false;
        Projects.Clear();
        Sel = null;
        _pendingJob = null;
        HasPending = false;
        if (value is not null) _ = ReloadProjectsAsync();
    }

    [RelayCommand]
    private async Task AddSite()
    {
        if (Owner is not { } owner) return;
        if (await SiteEditWindow.PickAsync(owner, null) is { } site)
        {
            try
            {
                GitMirrorSiteStore.Add(site);
                Note($"✔ 已新增 GitLab 站点「{site.Name}」");
            }
            catch (Exception ex)
            {
                Note("✘ " + ex.Message);
            }
        }
    }

    [RelayCommand]
    private async Task EditSite()
    {
        if (SiteSel is not { } row || Owner is not { } owner) return;
        if (await SiteEditWindow.PickAsync(owner, GitMirrorSiteStore.Clone(row.Model)) is { } site)
        {
            try
            {
                GitMirrorSiteStore.Update(site);
                Note($"✔ 已更新 GitLab 站点「{site.Name}」");
            }
            catch (Exception ex)
            {
                Note("✘ " + ex.Message);
            }
        }
    }

    [RelayCommand]
    private void RemoveSite()
    {
        if (SiteSel is not { } row) return;
        var name = row.Model.Name;
        GitMirrorSiteStore.Remove(row.Model.Id);
        Note($"已删除 GitLab 站点「{name}」");
    }

    // ===== 项目列表 =====

    private bool Matches(ProjectRowViewModel row)
    {
        // 「URL 导入的项目」= GitLab 记录了导入源（项目由「仓库 URL」方式导入）
        if (FilterIndex == 1 && string.IsNullOrWhiteSpace(row.Model.ImportUrl)) return false;
        if (FilterIndex == 2 && !row.HasUpstream) return false;
        if (string.IsNullOrWhiteSpace(SearchText)) return true;
        return row.ProjectPath.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)
               || row.UpstreamUrl.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    partial void OnSearchTextChanged(string value) => View.Refresh();
    partial void OnFilterIndexChanged(int value) => View.Refresh();

    partial void OnSelChanged(ProjectRowViewModel? value)
    {
        UpstreamInput = value?.UpstreamUrl ?? "";
    }

    /// <summary>从 GitLab 检索项目（翻页取全部），并标注每个项目的上游与当前同步状态。</summary>
    private async Task ReloadProjectsAsync()
    {
        if (SiteSel is not { } site)
        {
            StatusText = "△ 请先新增并选择 GitLab 站点";
            return;
        }
        var siteId = site.Model.Id;
        IsBusy = true;
        StatusText = $"正在从「{site.Model.Name}」检索项目…";
        try
        {
            var (list, hidden) = await Task.Run(async () =>
            {
                using var api = new GitLabApiClient(site.Model);
                return (await api.ListProjectsAsync(null, CancellationToken.None), api.HiddenPendingDeletion);
            });
            if (_detached || SiteSel?.Model.Id != siteId) return;

            Projects.Clear();
            foreach (var p in list)
                Projects.Add(MakeRow(site.Model, p));
            var withUpstream = Projects.Count(r => r.HasUpstream);
            var fromGitHub = Projects.Count(r => r.UpstreamSource == UpstreamSource.ImportUrl && UrlTools.IsGitHub(r.UpstreamUrl));
            StatusText = $"共 {Projects.Count} 个项目 · 识别到上游 {withUpstream} 个（GitHub 导入 {fromGitHub} 个）"
                         + (hidden > 0 ? $" · 另有 {hidden} 个已计划删除的项目未列出" : "");
        }
        catch (Exception ex)
        {
            if (_detached || SiteSel?.Model.Id != siteId) return;
            Projects.Clear();
            StatusText = "✘ 检索失败：" + ex.Message;
            Log("✘ 检索 GitLab 项目失败：" + ex.Message);
        }
        finally
        {
            if (!_detached) IsBusy = false;
        }
    }

    private ProjectRowViewModel MakeRow(GitMirrorSite site, GitLabProject project)
    {
        var (url, source) = GitMirrorResolver.ResolveUpstream(site, project);
        var row = new ProjectRowViewModel
        {
            Model = project,
            UpstreamUrl = UrlTools.ScrubCredentials(url),
            UpstreamSource = source,
        };
        switch (_rt.StateOf(project.Id))
        {
            case GitMirrorJobState.Queued:
                row.SetQueued();
                break;
            case GitMirrorJobState.Running:
                row.SetRunning(null);
                break;
            default:
                row.ApplyOutcome(_rt.LastOutcome(project.Id)?.Result);
                break;
        }
        return row;
    }

    [RelayCommand]
    private Task RefreshProjects() => ReloadProjectsAsync();

    // ===== 同步 =====

    private SyncJob MakeJob(ProjectRowViewModel row, bool preview, bool analyze = false) => new()
    {
        SiteId = SiteSel!.Model.Id,
        ProjectId = row.ProjectId,
        ProjectPath = row.ProjectPath,
        Options = new SyncOptions { Force = Force, Prune = Prune },
        PreviewOnly = preview,
        AnalyzeOnly = analyze,
        // 只读任务用项目列表里已有的项目信息，省一次 GitLab 接口调用；同步不传（运行时现读）
        KnownProject = preview || analyze ? row.Model : null,
    };

    /// <summary>加入同步队列；地址/站点缺失时给出明确指引。</summary>
    private bool Enqueue(ProjectRowViewModel? row, bool preview, bool analyze = false)
    {
        if (SiteSel is null)
        {
            Note("△ 请先选择 GitLab 站点");
            return false;
        }
        if (row is null)
        {
            Note("△ 请先在列表中选中一个项目");
            return false;
        }
        if (!row.HasUpstream)
        {
            Note("△ 未识别到上游地址：选中该项目，在下方「上游 URL」里填写 GitHub 地址后点「保存」");
            return false;
        }
        if (!_rt.Enqueue(MakeJob(row, preview, analyze)))
        {
            Note("△ 该项目已在同步队列中");
            return false;
        }
        row.SetQueued();
        return true;
    }

    [RelayCommand]
    private void SyncRow(ProjectRowViewModel? row) => Enqueue(row, false);

    /// <summary>行内「选择」按钮：表格行本身不向 UIA 暴露选中能力，靠这个按钮让自动化/读屏用户选中项目。</summary>
    [RelayCommand]
    private void SelectRow(ProjectRowViewModel? row) => Sel = row;

    [RelayCommand]
    private void SyncSelected() => Enqueue(Sel, false);

    [RelayCommand]
    private void Preview() => Enqueue(Sel, true);

    /// <summary>「更新日志」：整理会同步过去的提交、文件变化和上游现有文件（不改 GitLab），完成后弹出窗口。</summary>
    [RelayCommand]
    private void ChangeLog() => Enqueue(Sel, false, analyze: true);

    /// <summary>把当前筛选结果里识别到上游的项目全部入队（依次执行）。</summary>
    [RelayCommand]
    private void SyncAll()
    {
        var rows = View.OfType<ProjectRowViewModel>().Where(r => r.HasUpstream).ToList();
        if (rows.Count == 0)
        {
            Note("△ 当前列表里没有识别到上游地址的项目");
            return;
        }
        var count = 0;
        foreach (var row in rows)
        {
            if (_rt.Enqueue(MakeJob(row, false)))
            {
                row.SetQueued();
                count++;
            }
        }
        Note($"已把 {count} 个项目加入同步队列（依次执行，结果见「同步记录」）");
    }

    [RelayCommand]
    private void StopSync()
    {
        var cleared = _rt.Stop();
        Note(cleared > 0 || _rt.CurrentJob is not null ? $"已停止：清掉 {cleared} 个排队任务并取消当前任务" : "没有进行中的同步任务");
    }

    /// <summary>确认上一轮留下的强制覆盖 / 删除。</summary>
    [RelayCommand]
    private void Confirm()
    {
        if (_pendingJob is not { } job) return;
        if (_rt.Enqueue(job))
            Find(job.ProjectId)?.SetQueued();
        HasPending = false;
        _pendingJob = null;
    }

    private void OnProgress(SyncProgress progress) => Dispatcher.UIThread.Post(() =>
    {
        if (_detached) return;
        Find(progress.ProjectId)?.SetRunning(progress.Percent);
        StatusText = $"同步中 {progress.ProjectPath}：{progress.Stage}"
                     + (progress.Percent is { } p ? $" {p}%" : "")
                     + (_rt.QueueLength > 0 ? $"（后面还有 {_rt.QueueLength} 个）" : "");
    });

    private void OnCompleted(SyncJobOutcome outcome) => Dispatcher.UIThread.Post(() =>
    {
        if (_detached) return;
        var result = outcome.Result;
        Find(outcome.Job.ProjectId)?.ApplyOutcome(result);
        ResultText = $"[{outcome.Time:HH:mm:ss}]〔{result.EngineText}〕{Environment.NewLine}{result.Summary}"
                     + (result.Detail.Length > 0 ? Environment.NewLine + result.Detail : "");
        Log(result.Summary);
        // 队列空了就把状态行从"同步中 …"换成结果（还有任务在跑时保留进度文本，下一条进度会接着刷新）
        if (_rt.CurrentJob is null && _rt.QueueLength == 0)
            StatusText = result.Summary
                         + (result.PendingForce || result.PendingPrune || result.PendingWipe ? "（见下方，需确认）" : "");

        // 破坏性操作分两步：这一轮只报告，用户点「确认继续」后带 Confirmed 重新入队
        // （强制覆盖分叉分支 / 删除 GitLab 独有引用 / 推送疑似上游已清库的分支）
        if (result.PendingForce || result.PendingPrune || result.PendingWipe)
        {
            _pendingJob = new SyncJob
            {
                SiteId = outcome.Job.SiteId,
                ProjectId = outcome.Job.ProjectId,
                ProjectPath = outcome.Job.ProjectPath,
                Options = outcome.Job.Options,
                Confirmed = true,
            };
            HasPending = true;
            Sel = Find(outcome.Job.ProjectId);
        }
        else
        {
            _pendingJob = null;
            HasPending = false;
        }
    });

    /// <summary>整理更新内容的任务结束：弹出「更新日志」窗口。视图已经切走时不开，免得挡住别的工具（结果在同步记录里）。</summary>
    private void OnAnalyzeCompleted(SyncJobOutcome outcome) => Dispatcher.UIThread.Post(() =>
    {
        if (_detached || outcome.ChangeLog is not { } log || Owner is not { } owner) return;
        // 同时开着两个更新日志窗口没有意义：前一个没关时不再弹（需要看就关掉后重新点）
        if (_changeLogOpen) return;
        if (_rt.CurrentJob is null && _rt.QueueLength == 0) StatusText = outcome.Result.Summary;
        var vm = new ChangeLogViewModel(log, outcome.Job);
        vm.CopyToClipboard = async text =>
        {
            if (TopLevel.GetTopLevel(owner)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        };
        try
        {
            var window = new ChangeLogWindow { DataContext = vm };
            window.Closed += (_, _) => _changeLogOpen = false;
            _changeLogOpen = true;
            window.ShowDialog(owner);
        }
        catch
        {
            _changeLogOpen = false;
        }
    });

    private bool _changeLogOpen;

    private void OnQueueChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_detached) return;
        foreach (var row in Projects)
        {
            var state = _rt.StateOf(row.ProjectId);
            if (state == GitMirrorJobState.Running && row.SyncTag == "Queued") row.SetRunning(null);
            else if (state == GitMirrorJobState.Queued && row.SyncTag == "Idle") row.SetQueued();
            else if (state == GitMirrorJobState.Idle && row.SyncTag is "Queued" or "Running")
                row.ApplyOutcome(_rt.LastOutcome(row.ProjectId)?.Result);   // 队列被清空：回到最近一次结果
        }
    });

    // ===== 上游地址 =====

    [RelayCommand]
    private void SaveUpstream()
    {
        if (SiteSel is not { } site || Sel is not { } row)
        {
            Log("△ 请先在列表中选中一个项目");
            return;
        }
        try
        {
            var url = UrlTools.NormalizeUpstream(UpstreamInput);
            GitMirrorSiteStore.SetUpstreamOverride(site.Model.Id, row.ProjectId, url);
            row.UpstreamUrl = UrlTools.ScrubCredentials(url);
            row.UpstreamSource = UpstreamSource.Override;
            Note($"✔ 已保存 {row.ProjectPath} 的上游地址（只在本工具内生效，不改 GitLab 项目设置）");
        }
        catch (Exception ex)
        {
            Note("✘ " + ex.Message);
        }
    }

    [RelayCommand]
    private void ClearUpstream()
    {
        if (SiteSel is not { } site || Sel is not { } row) return;
        GitMirrorSiteStore.SetUpstreamOverride(site.Model.Id, row.ProjectId, null);
        var (url, source) = GitMirrorResolver.ResolveUpstream(site.Model, row.Model);
        row.UpstreamUrl = UrlTools.ScrubCredentials(url);
        row.UpstreamSource = source;
        UpstreamInput = row.UpstreamUrl;
        Note($"已清除 {row.ProjectPath} 的手工上游地址");
    }

    // ===== 其它 =====

    [RelayCommand]
    private void OpenProject(ProjectRowViewModel? row) => OpenUrl((row ?? Sel)?.Model.WebUrl);

    /// <summary>点表格里的上游地址：在浏览器里打开上游仓库页面（顺带选中这一行）。</summary>
    [RelayCommand]
    private void OpenUpstream(ProjectRowViewModel? row)
    {
        if (row is null) return;
        Sel = row;
        if (row.UpstreamWebUrl is not { } url)
        {
            Note($"△ {row.ProjectPath} 的上游地址不是网页地址，没法在浏览器里打开");
            return;
        }
        OpenUrl(url);
    }

    [RelayCommand]
    private async Task CopyUpstream()
    {
        if (Sel is not { HasUpstream: true } row || Owner is not { } owner) return;
        if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(row.UpstreamUrl);
        Note($"✔ 已复制 {row.ProjectPath} 的上游地址（不含凭据）");
    }

    private void RefreshGitInfo()
    {
        _rt.ReprobeGit();
        var ok = GitCommandLine.GitPath is not null;
        var text = ok ? $"git {GitCommandLine.Version}" : "✘ 未找到 git";
        var tip = ok ? "本机中转同步使用这个 git（沿用本机 git 配置里的代理与凭据）" : GitCommandLine.ProbeError ?? "";
        Dispatcher.UIThread.Post(() =>
        {
            if (_detached) return;
            GitInfoText = text;
            GitInfoTip = tip;
            GitInfoBrush = ok ? OkBrush : BadBrush;
        });
    }

    [RelayCommand]
    private Task ReprobeGit() => Task.Run(RefreshGitInfo);

    [RelayCommand]
    private void ClearCache()
    {
        try
        {
            var bytes = GitMirrorSiteStore.ClearCache();
            Note($"✔ 已清理本机缓存（含导出的上游文件），释放 {bytes / 1024.0 / 1024.0:F1} MB");
        }
        catch (Exception ex)
        {
            Note("✘ " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenCacheDir()
    {
        try
        {
            Directory.CreateDirectory(GitMirrorSiteStore.CacheRoot);
            Process.Start(new ProcessStartInfo { FileName = GitMirrorSiteStore.CacheRoot, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Note("✘ 打开缓存目录失败：" + ex.Message);
        }
    }

    private void OpenUrl(string? url)
    {
        if (!UrlTools.IsHttp(url ?? "")) return;
        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // 打不开要让用户看见（没有默认浏览器、协议没关联等），不能只写调试输出
            Note("✘ 打开链接失败：" + ex.Message + "（地址：" + url + "）");
        }
    }

    // ===== 同步记录 =====

    private void OnHistoryAdded(GitMirrorLogItem item) => Dispatcher.UIThread.Post(() =>
    {
        if (_detached) return;
        Items.Add(new LogItemViewModel { Model = item });
        while (Items.Count > MaxItems) Items.RemoveAt(0);
        RefreshStats();
    });

    private void RefreshStats() => StatsText =
        $"共 {Items.Count} 条（保存在本机，重启后仍在）· 完成 {Items.Count(i => i.Model.Kind == GitMirrorLogKind.Done)}" +
        $" · 待确认 {Items.Count(i => i.Model.Kind == GitMirrorLogKind.Warn)} · 错误 {Items.Count(i => i.Model.Kind == GitMirrorLogKind.Error)}" +
        $" · 操作/预览 {Items.Count(i => i.Model.Kind == GitMirrorLogKind.Info)}";

    [RelayCommand]
    private void ClearLog()
    {
        Items.Clear();
        // 内存里的和库里的（含以前打开时留下的）一起清
        _rt.ClearHistory();
        RefreshStats();
        _host.Log(GitMirrorToolModule.ToolTitle, "已清空同步记录");
    }

    [RelayCommand]
    private async Task CopyAllLog()
    {
        if (Items.Count == 0)
        {
            Log("△ 同步记录为空");
            return;
        }
        if (Owner is not { } owner) return;
        if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clipboard) return;
        var sb = new StringBuilder();
        foreach (var item in Items)
            sb.Append(item.TimeText).Append('\t').Append(item.KindText).Append('\t').AppendLine(item.Message);
        await clipboard.SetTextAsync(sb.ToString());
        Log($"✔ 已复制 {Items.Count} 条同步记录");
    }
}
