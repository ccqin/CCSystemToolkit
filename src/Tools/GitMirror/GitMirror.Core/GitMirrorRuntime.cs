using System.Diagnostics;

namespace GitMirror.Core;

/// <summary>某个项目在运行时里的状态。</summary>
public enum GitMirrorJobState
{
    Idle,
    Queued,
    Running,
}

/// <summary>
/// 同步运行时（进程级单例）：任务串行队列、当前任务的取消、进度与记录。
/// 任务在后台执行，切换工具视图不会中断；事件都在后台线程触发，订阅方自行调度到界面线程。
/// 同步记录写进统一的 SQLite 库，第一次用到时读回：重启后记录和每个项目上次的同步状态都还在。
/// </summary>
public sealed class GitMirrorRuntime
{
    private const int MaxHistory = 1000;
    private readonly object _sync = new();
    private readonly Queue<SyncJob> _queue = new();
    private readonly Dictionary<int, SyncJobOutcome> _lastOutcome = [];
    private readonly List<GitMirrorLogItem> _history = [];
    private CancellationTokenSource? _current;
    private SyncJob? _currentJob;
    private bool _pumping;
    private bool _historyLoaded;

    private GitMirrorRuntime() { }

    public static GitMirrorRuntime Instance { get; } = new();

    /// <summary>当前任务的阶段/百分比变化。</summary>
    public event Action<SyncProgress>? ProgressChanged;

    /// <summary>一个任务结束（成功/失败/取消/预览）。整理更新内容的任务走 <see cref="AnalyzeCompleted"/>。</summary>
    public event Action<SyncJobOutcome>? JobCompleted;

    /// <summary>整理更新内容的任务结束（<see cref="SyncJobOutcome.ChangeLog"/> 里是结果）。</summary>
    public event Action<SyncJobOutcome>? AnalyzeCompleted;

    /// <summary>排队或执行中的任务有增减。</summary>
    public event Action? QueueChanged;

    /// <summary>同步记录里新增一条（已进历史、已落库）。</summary>
    public event Action<GitMirrorLogItem>? HistoryAdded;

    public SyncJob? CurrentJob
    {
        get { lock (_sync) return _currentJob; }
    }

    public int QueueLength
    {
        get { lock (_sync) return _queue.Count; }
    }

    public GitMirrorJobState StateOf(int projectId)
    {
        lock (_sync)
        {
            if (_currentJob?.ProjectId == projectId) return GitMirrorJobState.Running;
            return _queue.Any(j => j.ProjectId == projectId) ? GitMirrorJobState.Queued : GitMirrorJobState.Idle;
        }
    }

    /// <summary>某项目最近一次同步 / 预览任务的结果（含以前打开时留下的）。</summary>
    public SyncJobOutcome? LastOutcome(int projectId)
    {
        lock (_sync)
        {
            EnsureHistory();
            return _lastOutcome.TryGetValue(projectId, out var outcome) ? outcome : null;
        }
    }

    public GitMirrorLogItem[] SnapshotHistory()
    {
        lock (_sync)
        {
            EnsureHistory();
            return [.. _history];
        }
    }

    public void ClearHistory()
    {
        lock (_sync)
        {
            EnsureHistory();
            // 记录清掉了，列表里"上次同步状态"也一并忘掉，免得还挂着一条已经查不到的旧结果
            _history.Clear();
            _lastOutcome.Clear();
        }
        GitMirrorRecordStore.Clear();
    }

    /// <summary>记一条操作说明（站点增删改、保存上游地址、清理缓存……）：进同步记录并落库，不是任务结果。</summary>
    public void AddNote(string message)
    {
        GitMirrorLogItem item;
        lock (_sync)
        {
            EnsureHistory();
            item = new GitMirrorLogItem { Kind = GitMirrorLogKind.Info, Message = message };
            Add(item);
        }
        GitMirrorRecordStore.Append(item);
        HistoryAdded?.Invoke(item);
    }

    /// <summary>重新探测本机 git（安装之后调用）；返回是否找到。</summary>
    public bool ReprobeGit() => GitCommandLine.Probe().Length > 0;

    /// <summary>
    /// 把某个提交的文件导出到本机文件夹（%LOCALAPPDATA%\SystemToolkit\gitmirror\export\…），返回文件夹路径。
    /// 用的是本机缓存里的对象，不联网；缓存不在了要先点一次「更新日志」或「预览差异」。
    /// </summary>
    public static async Task<string> ExportAsync(SyncJob job, string oid, Action<string, int?>? progress, CancellationToken ct)
    {
        var site = GitMirrorSiteStore.Find(job.SiteId)
            ?? throw new InvalidOperationException("站点已被删除");
        var cacheDir = Path.Combine(GitMirrorSiteStore.CacheRoot, $"{site.Id}-{job.ProjectId}.git");
        EnsureGit();
        // 只读本地缓存：不需要上游与 GitLab 的地址，也就不走 RelaySyncService 的构造（那要求项目有 GitLab 克隆地址）
        var target = Path.Combine(GitMirrorSiteStore.ExportRoot, $"{site.Id}-{job.ProjectId}");
        await TreeExport.ExportAsync(cacheDir, oid, target, new GitRunContext { Progress = progress }, ct).ConfigureAwait(false);
        return target;
    }

    /// <summary>入队（同一项目已在排队/执行时不重复入队，返回 false）。</summary>
    public bool Enqueue(SyncJob job)
    {
        lock (_sync)
        {
            if (_currentJob?.ProjectId == job.ProjectId && _currentJob.SiteId == job.SiteId) return false;
            if (_queue.Any(j => j.ProjectId == job.ProjectId && j.SiteId == job.SiteId)) return false;
            _queue.Enqueue(job);
            if (_pumping) return true;
            _pumping = true;
        }
        _ = Task.Run(PumpAsync);
        QueueChanged?.Invoke();
        return true;
    }

    /// <summary>清空队列并取消当前任务；返回被清掉的排队数。</summary>
    public int Stop()
    {
        int cleared;
        lock (_sync)
        {
            cleared = _queue.Count;
            _queue.Clear();
            _current?.Cancel();
        }
        QueueChanged?.Invoke();
        return cleared;
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            SyncJob job;
            CancellationToken ct;
            lock (_sync)
            {
                if (_queue.Count == 0)
                {
                    _pumping = false;
                    _current = null;
                    _currentJob = null;
                    break;
                }
                job = _queue.Dequeue();
                _current = new CancellationTokenSource();
                _currentJob = job;
                ct = _current.Token;
            }
            QueueChanged?.Invoke();

            SyncJobOutcome outcome;
            try
            {
                outcome = await RunAsync(job, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // RunAsync 内部已经兜底，这里只防万一
                outcome = new SyncJobOutcome { Job = job, Result = new SyncResult { Summary = $"✘ {job.ProjectPath}：{ex.Message}" } };
            }
            Record(outcome);
        }
        QueueChanged?.Invoke();
    }

    private async Task<SyncJobOutcome> RunAsync(SyncJob job, CancellationToken ct)
    {
        void Progress(string stage, int? percent) => ProgressChanged?.Invoke(new SyncProgress
        {
            ProjectId = job.ProjectId,
            ProjectPath = job.ProjectPath,
            Stage = stage,
            Percent = percent,
        });

        SyncResult result = new() { Summary = "" };
        ChangeLog? changeLog = null;
        var engineText = "";
        try
        {
            var site = GitMirrorSiteStore.Find(job.SiteId)
                ?? throw new InvalidOperationException("站点已被删除");
            using var api = new GitLabApiClient(site);
            // 只读任务（预览 / 更新日志）直接用项目列表里已有的项目信息，省一次 GitLab 接口调用（一秒多）；
            // 同步要推代码，项目信息（导入源、默认分支、克隆地址）现读
            GitLabProject project;
            if (job.KnownProject is { } known && (job.PreviewOnly || job.AnalyzeOnly))
            {
                Progress("计算差异计划", null);
                project = known;
            }
            else
            {
                Progress("读取项目信息", null);
                project = await api.GetProjectAsync(job.ProjectId, ct).ConfigureAwait(false);
            }

            var (upstream, _) = GitMirrorResolver.ResolveUpstream(site, project);
            if (string.IsNullOrWhiteSpace(upstream))
                throw new InvalidOperationException(
                    "未识别到上游地址：选中该项目，在「上游 URL」里填写后保存（或在站点设置里配上游 URL 模板）");
            upstream = UrlTools.NormalizeUpstream(upstream);

            // 预览和整理更新日志都只读，固定走本机中转（原生镜像没有预览）
            var engine = job.PreviewOnly || job.AnalyzeOnly ? SyncEngine.Relay : GitMirrorResolver.ResolveEngine(site.Engine, project);
            engineText = GitMirrorSite.EngineText(engine);

            if (engine == SyncEngine.Native)
            {
                result = await NativeMirrorService.SyncAsync(api, project, upstream, job.Options, job.Confirmed,
                    site.GitHubToken, Progress, ct).ConfigureAwait(false);
            }
            else
            {
                EnsureGit();
                var cacheDir = Path.Combine(GitMirrorSiteStore.CacheRoot, $"{site.Id}-{project.Id}.git");
                var relay = new RelaySyncService(site, project, upstream, cacheDir, Progress, ct);
                Progress("计算差异计划", null);
                // 预览、更新日志只读：刚读过远端（2 分钟内）就沿用，不重复连 GitHub / GitLab；真正同步要推最新的，每次都读
                var plan = await relay.PlanAsync(allowCachedUpstream: job.PreviewOnly || job.AnalyzeOnly).ConfigureAwait(false);
                if (job.AnalyzeOnly)
                {
                    Progress("整理更新日志", 60);
                    var logWatch = Stopwatch.StartNew();
                    changeLog = await relay.BuildChangeLogAsync(plan, project.PathWithNamespace).ConfigureAwait(false);
                    var logSeconds = logWatch.Elapsed.TotalSeconds;
                    result = changeLog.ToResult($"⏱ 耗时 {relay.TimedSeconds + logSeconds:0.0} 秒：{relay.TimingLine} · 整理更新日志 {logSeconds:0.0} 秒");
                }
                else
                {
                    result = job.PreviewOnly
                        ? relay.DescribePlan(plan, job.Options, project.PathWithNamespace)
                        : await relay.ExecuteAsync(plan, job.Options, job.Confirmed, project.PathWithNamespace).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            result = new SyncResult { Summary = $"■ {job.ProjectPath}：已取消", Canceled = true, Success = true };
        }
        catch (Exception ex)
        {
            // 首行当摘要（行状态 / 统一日志 / 同步记录都按单行展示），其余行（命令输出、排查提示）放明细
            var breakAt = ex.Message.IndexOf('\n');
            var summary = breakAt < 0 ? ex.Message : ex.Message[..breakAt].TrimEnd('\r');
            result = new SyncResult
            {
                Summary = $"✘ {job.ProjectPath}：{summary}",
                Detail = breakAt < 0 ? "" : ex.Message[(breakAt + 1)..].ReplaceLineEndings("\n"),
            };
        }

        return new SyncJobOutcome
        {
            Job = job,
            Result = new SyncResult
            {
                Summary = result.Summary,
                Detail = result.Detail,
                Success = result.Success,
                UpToDate = result.UpToDate,
                Canceled = result.Canceled,
                PendingForce = result.PendingForce,
                PendingPrune = result.PendingPrune,
                PendingWipe = result.PendingWipe,
                Preview = result.Preview,
                EngineText = engineText,
            },
            ChangeLog = changeLog,
        };
    }

    /// <summary>本机中转需要 git：没探测过就探测，没有就抛中文说明。</summary>
    private static void EnsureGit()
    {
        if (GitCommandLine.GitPath is null) GitCommandLine.Probe();
        if (GitCommandLine.GitPath is null)
            throw new InvalidOperationException(GitCommandLine.ProbeError ?? "本机未安装 git");
    }

    /// <summary>第一次用到记录时从库里读回（进程里只读一次；调用方持锁）。</summary>
    private void EnsureHistory()
    {
        if (_historyLoaded) return;
        _historyLoaded = true;   // 读失败也只读一次，免得每次调用都去碰数据库
        foreach (var item in GitMirrorRecordStore.LoadRecent(MaxHistory)) Add(item);
    }

    /// <summary>进内存历史，任务结果同时更新项目的"上次状态"（调用方持锁）。按时间顺序调用，最后一条就是最近一次。</summary>
    private void Add(GitMirrorLogItem item)
    {
        _history.Add(item);
        // 整理更新内容的任务只是看一眼，不顶掉这个项目在列表里的同步 / 预览状态
        if (item.Job is { AnalyzeOnly: false } job && item.Result is { } result)
            _lastOutcome[job.ProjectId] = new SyncJobOutcome { Job = job, Result = result, Time = item.Time };
        while (_history.Count > MaxHistory) _history.RemoveAt(0);
    }

    private void Record(SyncJobOutcome outcome)
    {
        GitMirrorLogItem item;
        lock (_sync)
        {
            EnsureHistory();
            var r = outcome.Result;
            // 取消不算"待确认"（那是给停在确认步的任务的），归到系统类
            var kind = r.Preview || r.Canceled ? GitMirrorLogKind.Info
                : r.Summary.StartsWith('△') ? GitMirrorLogKind.Warn
                : r.Summary.StartsWith('✘') ? GitMirrorLogKind.Error
                : GitMirrorLogKind.Done;
            item = new GitMirrorLogItem
            {
                Kind = kind,
                Message = r.Summary + (r.EngineText.Length > 0 ? $"〔{r.EngineText}〕" : ""),
                Detail = r.Detail,
                Job = outcome.Job,
                Result = r,
            };
            Add(item);
        }
        GitMirrorRecordStore.Append(item);
        HistoryAdded?.Invoke(item);
        if (outcome.Job.AnalyzeOnly) AnalyzeCompleted?.Invoke(outcome);
        else JobCompleted?.Invoke(outcome);
    }
}
