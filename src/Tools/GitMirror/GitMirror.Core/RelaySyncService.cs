using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GitMirror.Core;

/// <summary>一个引用（分支/标签）在本次同步中的情况。</summary>
public enum RefChangeKind
{
    /// <summary>上游有、GitLab 没有。</summary>
    New,

    /// <summary>GitLab 现有提交是上游新提交的祖先，可直接快进。</summary>
    FastForward,

    /// <summary>GitLab 现有提交不在上游历史里（GitLab 上有独有提交，或两边历史无关）。</summary>
    Diverged,

    /// <summary>标签在上游被重新指向。</summary>
    TagMoved,

    UpToDate,

    /// <summary>GitLab 有、上游没有（上游已删除，或只在 GitLab 上建的）。</summary>
    GitLabOnly,
}

/// <summary>差异计划里的一条。</summary>
public sealed class RefChange
{
    public required string Ref { get; init; }
    public required RefChangeKind Kind { get; init; }
    public string? OldOid { get; init; }
    public string NewOid { get; init; } = "";

    /// <summary>分叉时 GitLab 一侧独有的提交数（强制覆盖会丢掉它们）。</summary>
    public int GitLabOnlyCommits { get; init; }

    /// <summary>上游比 GitLab 多出的提交数；null = 算不出（试推比对拿不到两边的提交，或分支太多没逐个算）。</summary>
    public int? IncomingCommits { get; init; }

    /// <summary>这一变化带来的文件变化（新增 / 删除 / 改动），清库预警也靠它；null = 没有算。</summary>
    public FileChangeStats? Stats { get; init; }

    public bool IsTag => Ref.StartsWith("refs/tags/", StringComparison.Ordinal);

    public string ShortName =>
        Ref.StartsWith("refs/heads/", StringComparison.Ordinal) ? Ref["refs/heads/".Length..]
        : Ref.StartsWith("refs/tags/", StringComparison.Ordinal) ? Ref["refs/tags/".Length..]
        : Ref;
}

/// <summary>上游与 GitLab 的差异计划（本机中转引擎用）。</summary>
public sealed class SyncPlan
{
    public required List<RefChange> Changes { get; init; }
    public required int UpstreamHeads { get; init; }
    public required int UpstreamTags { get; init; }

    /// <summary>
    /// 令牌只能推送、不能读取 GitLab 仓库（缺 Code: Download）：差异靠试推探明，
    /// 看不到 GitLab 上多出来的分支，分叉分支的 GitLab 独有提交数未知。
    /// </summary>
    public bool PushOnly { get; init; }

    /// <summary>上游的默认分支名（GitLab 项目上记的）。</summary>
    public string DefaultBranch { get; init; } = "";

    /// <summary>上游默认分支当前的提交；整理更新日志、导出文件时用。上游没有这个分支时取第一个分支，都没有为空串。</summary>
    public string DefaultBranchOid { get; init; } = "";

    /// <summary>
    /// 这次任务没有连远端，而是沿用了多少秒前读到的上游与 GitLab 状态（见 <see cref="UpstreamSnapshots"/>）；
    /// null = 这次任务里刚从远端读的。
    /// </summary>
    public int? ReusedStateSeconds { get; init; }
}

/// <summary>
/// 本机中转同步引擎：本机 git 把上游对象取到本地裸仓库缓存（增量），算出差异计划，再推送到 GitLab。
/// 上游 → GitLab 全程在本机发生，不依赖 GitLab 的许可，也能用上本机访问 GitHub 的代理。
/// </summary>
public sealed class RelaySyncService
{
    /// <summary>比对用的 GitLab 一侧引用在缓存里的落脚命名空间。</summary>
    private const string ComparePrefix = "refs/tool/gitlab/";

    /// <summary>每批推送的引用说明总长上限（Windows 命令行上限 32767 字符，分批留余量）。</summary>
    private const int MaxSpecChars = 16000;

    /// <summary>最多逐个分析多少个分支的文件变化（分支特别多的仓库不逐个算，免得拖慢同步；默认分支不计入）。</summary>
    private const int MaxAnalyzedBranches = 25;

    /// <summary>更新日志里每个分支最多列出多少个提交。</summary>
    private const int MaxListedCommits = 300;

    private readonly GitRunContext _ctx;
    private readonly string _cacheDir;
    private readonly string _upstreamUrl;
    private readonly string _gitlabUrl;
    private readonly CancellationToken _ct;
    private readonly bool _syncLfs;
    private readonly string _defaultBranch;

    /// <summary>GitLab 项目页面地址（更新日志窗口里「打开 GitLab」用）。</summary>
    private readonly string _gitlabWebUrl;

    /// <summary>已经逐个分析过的分支数（见 <see cref="MaxAnalyzedBranches"/>）。</summary>
    private int _analyzedBranches;

    /// <summary>分析文件变化时顺带拿到的逐文件清单（键 = "旧提交..新提交"），整理更新日志时直接用。</summary>
    private readonly Dictionary<string, List<FileChange>> _fileChanges = new(StringComparer.Ordinal);

    /// <summary>各阶段耗时（秒），写进结果明细的最后一行：慢在网络还是本地比对，一眼能看出来。</summary>
    private readonly List<(string Name, double Seconds)> _timings = [];

    /// <summary>各阶段耗时的一行文字（如「上游 2.9 秒 · GitLab 1.6 秒 · 比对 0.2 秒」）；更新日志窗口的结果也带上它。</summary>
    public string TimingLine => string.Join(" · ", _timings.Select(t => $"{t.Name} {t.Seconds:0.0} 秒"));

    /// <summary>各阶段耗时合计（秒）。</summary>
    public double TimedSeconds => _timings.Sum(t => t.Seconds);

    private async Task<T> Time<T>(string stage, Func<Task<T>> body)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            return await body().ConfigureAwait(false);
        }
        finally
        {
            _timings.Add((stage, watch.Elapsed.TotalSeconds));
        }
    }

    private async Task Time(string stage, Func<Task> body) =>
        await Time<object?>(stage, async () =>
        {
            await body().ConfigureAwait(false);
            return null;
        }).ConfigureAwait(false);

    /// <summary>不含凭据的地址（只用于结果文本）。</summary>
    public string UpstreamDisplay { get; }

    public string GitLabDisplay { get; }

    public RelaySyncService(GitMirrorSite site, GitLabProject project, string upstream, string cacheDir,
        Action<string, int?>? progress, CancellationToken ct)
    {
        _ct = ct;
        _ctx = new GitRunContext
        {
            IgnoreTlsErrors = site.IgnoreTlsErrors,
            Progress = progress,
            GitHubProxy = SystemProxy.ResolveGitHubProxy(site),
        };
        foreach (var secret in new[] { site.Token, site.GitHubToken })
        {
            if (!string.IsNullOrWhiteSpace(secret)) _ctx.Secrets.Add(secret.Trim());
        }
        _upstreamUrl = BuildUpstreamFetchUrl(upstream, site);
        _gitlabUrl = BuildGitLabPushUrl(project, site);
        _syncLfs = site.SyncLfs;
        _defaultBranch = project.DefaultBranch?.Trim() ?? "";
        _gitlabWebUrl = project.WebUrl?.Trim() ?? "";
        UpstreamDisplay = UrlTools.ScrubCredentials(_upstreamUrl);
        GitLabDisplay = UrlTools.ScrubCredentials(_gitlabUrl);
        _cacheDir = cacheDir;
    }

    /// <summary>上游取数地址：原地址带凭据就原样用；GitHub 地址配了令牌则注入令牌。</summary>
    internal static string BuildUpstreamFetchUrl(string upstream, GitMirrorSite site)
    {
        var url = upstream.Trim();
        if (UrlTools.HasUserInfo(url)) return url;
        if (!string.IsNullOrWhiteSpace(site.GitHubToken) && UrlTools.IsHttp(url) && UrlTools.IsGitHub(url))
            return UrlTools.WithCredentials(url, "x-access-token", site.GitHubToken.Trim());
        return url;
    }

    /// <summary>
    /// GitLab 推送地址：推送方式为 SSH 时用项目的 SSH 地址（走本机密钥，同 bachp/git-mirror 的默认做法，
    /// 不占用令牌的推送权限）；否则用 HTTP(S) 地址注入站点令牌（git 的 HTTP 基本认证）。
    /// </summary>
    public static string BuildGitLabPushUrl(GitLabProject project, GitMirrorSite site)
    {
        if (site.PushTransport == PushTransport.Ssh)
        {
            if (string.IsNullOrWhiteSpace(project.SshUrlToRepo))
                throw new InvalidOperationException("项目没有 SSH 克隆地址，不能用 SSH 推送：把站点设置里的推送方式改回「HTTPS + 访问令牌」");
            return project.SshUrlToRepo.Trim();
        }
        if (string.IsNullOrWhiteSpace(project.HttpUrlToRepo))
            throw new InvalidOperationException("项目没有可用的 HTTP 克隆地址");
        var url = project.HttpUrlToRepo.Trim();
        return UrlTools.IsHttp(url) && !string.IsNullOrWhiteSpace(site.Token)
            ? UrlTools.WithCredentials(url, "oauth2", site.Token.Trim())
            : url;
    }

    /// <summary>
    /// 计算差异计划：读上游 → 读 GitLab → 逐个引用比对（新分支 / 已是最新 / 快进 / 分叉）。只动本地缓存，不改 GitLab。
    /// <paramref name="allowCachedUpstream"/>：刚读过远端（<see cref="UpstreamSnapshots.MaxAge"/> 之内）就沿用、不再连——
    /// 给预览、更新日志这类只读任务用；真正同步要推最新的，不沿用。
    /// </summary>
    public async Task<SyncPlan> PlanAsync(bool allowCachedUpstream = false)
    {
        // 耗时从这次计划重新计（同一个对象被反复调用时不累加；随后的 ExecuteAsync 会接着记「推送」）
        _timings.Clear();
        // 先记下缓存在不在：下面会把它建出来，建完就分不清"刚被清理掉"和"一直都在"了
        var cachePresent = File.Exists(Path.Combine(_cacheDir, "HEAD"));
        _ctx.Report("准备本地缓存");
        Directory.CreateDirectory(_cacheDir);
        if (!cachePresent)
            await GitAsync("init", "--bare", "--quiet").ConfigureAwait(false);

        var (upstream, reused) = await Time("上游", () => ReadUpstreamAsync(allowCachedUpstream, cachePresent)).ConfigureAwait(false);
        if (upstream.Count == 0)
            throw new GitOperationException($"上游仓库没有分支和标签：{UpstreamDisplay}");

        int? reusedSeconds = null;
        Dictionary<string, string> gitlab;
        if (reused is { } age && await TryReadLocalGitLabAsync().ConfigureAwait(false) is { } local)
        {
            // 上游状态是沿用来的（2 分钟内）：那次任务紧接着就取过 GitLab 的引用，比对用的命名空间里就是 GitLab 当时的样子，
            // 只读任务一并沿用，完全不连远端。推送过之后这份状态会作废（见 ExecuteAsync），不会拿旧的当现状。
            _ctx.Report($"沿用 {age} 秒前读到的 GitLab 状态（不重复连远端）");
            gitlab = local;
            reusedSeconds = age;
        }
        else
        {
            try
            {
                _ctx.Report("读取 GitLab 的分支、标签");
                gitlab = await Time("GitLab", ReadGitLabAsync).ConfigureAwait(false);
            }
            catch (GitOperationException ex) when (GitReadDeniedPattern.IsMatch(ex.Message))
            {
                // 令牌能推不能读（GitLab 精细权限令牌只给了 Code: Push，没给 Code: Download）：改用试推探明差异
                return await PlanByDryRunAsync(upstream).ConfigureAwait(false);
            }
        }

        var compareWatch = Stopwatch.StartNew();
        var changes = new List<RefChange>();
        foreach (var (refName, newOid) in upstream.OrderBy(u => u.Key, StringComparer.Ordinal))
        {
            if (!gitlab.TryGetValue(refName, out var oldOid))
            {
                changes.Add(new RefChange { Ref = refName, Kind = RefChangeKind.New, NewOid = newOid });
                continue;
            }
            if (oldOid == newOid)
            {
                changes.Add(new RefChange { Ref = refName, Kind = RefChangeKind.UpToDate, OldOid = oldOid, NewOid = newOid });
                continue;
            }
            if (refName.StartsWith("refs/tags/", StringComparison.Ordinal))
            {
                changes.Add(new RefChange { Ref = refName, Kind = RefChangeKind.TagMoved, OldOid = oldOid, NewOid = newOid });
                continue;
            }
            if (await IsAncestorAsync(oldOid, newOid).ConfigureAwait(false))
            {
                // 快进也算一下会带过去什么（提交数、文件增删）：上游删库只剩一个说明文件时，快进同样会让 GitLab 上的文件消失
                var ahead = await AnalyzeAsync(oldOid, newOid, refName).ConfigureAwait(false);
                changes.Add(new RefChange
                {
                    Ref = refName, Kind = RefChangeKind.FastForward, OldOid = oldOid, NewOid = newOid,
                    IncomingCommits = ahead.Commits, Stats = ahead.Stats,
                });
                continue;
            }
            var both = await AnalyzeAsync(oldOid, newOid, refName).ConfigureAwait(false);
            changes.Add(new RefChange
            {
                Ref = refName,
                Kind = RefChangeKind.Diverged,
                OldOid = oldOid,
                NewOid = newOid,
                GitLabOnlyCommits = await CountCommitsAsync(from: oldOid, notIn: newOid).ConfigureAwait(false),
                IncomingCommits = both.Commits, Stats = both.Stats,
            });
        }
        foreach (var refName in gitlab.Keys.Where(k => !upstream.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal))
            changes.Add(new RefChange { Ref = refName, Kind = RefChangeKind.GitLabOnly, OldOid = gitlab[refName] });
        _timings.Add(("比对", compareWatch.Elapsed.TotalSeconds));

        return new SyncPlan
        {
            Changes = changes,
            UpstreamHeads = upstream.Keys.Count(k => k.StartsWith("refs/heads/", StringComparison.Ordinal)),
            UpstreamTags = upstream.Keys.Count(k => k.StartsWith("refs/tags/", StringComparison.Ordinal)),
            DefaultBranch = _defaultBranch,
            DefaultBranchOid = PickDefaultOid(upstream),
            ReusedStateSeconds = reusedSeconds,
        };
    }

    /// <summary>
    /// 缓存的比对命名空间里 GitLab 的分支与标签（上次读 GitLab 时取进来的）；从没取成功过（比如令牌读不了 GitLab）返回 null。
    /// </summary>
    private async Task<Dictionary<string, string>?> TryReadLocalGitLabAsync()
    {
        var refs = await LocalRefsAsync((ComparePrefix + "heads/", "refs/heads/"), (ComparePrefix + "tags/", "refs/tags/")).ConfigureAwait(false);
        return refs.Count == 0 ? null : refs;
    }

    /// <summary>上游默认分支当前的提交：默认分支名对不上时取名字最靠前的分支。</summary>
    private string PickDefaultOid(Dictionary<string, string> upstream) =>
        upstream.GetValueOrDefault("refs/heads/" + _defaultBranch)
        ?? upstream.Where(u => u.Key.StartsWith("refs/heads/", StringComparison.Ordinal))
            .OrderBy(u => u.Key, StringComparer.Ordinal).Select(u => u.Value).FirstOrDefault()
        ?? "";

    /// <summary>
    /// 上游当前的分支与标签。git fetch 一次连接就够（它先问上游有哪些引用，再取本机缺的对象）：
    /// 取完后缓存里的分支、标签就是上游的镜像，直接从缓存读，不用再单独 ls-remote 一遍。
    /// 返回的第二项：沿用的是多少秒前读到的状态（这次任务里刚读的为 null）。
    /// <paramref name="cachePresent"/>：这次任务开始前缓存就在（见 <see cref="PlanAsync"/>）；缓存刚被清掉时沿用不了。
    /// </summary>
    private async Task<(Dictionary<string, string> Refs, int? AgeSeconds)> ReadUpstreamAsync(bool allowCached, bool cachePresent)
    {
        var key = _cacheDir + "|" + _upstreamUrl;
        if (allowCached && cachePresent && UpstreamSnapshots.TryGet(key, out var cached, out var age))
        {
            _ctx.Report($"沿用 {age} 秒前读到的上游状态（不重复连 GitHub）");
            return (cached, age);
        }
        await FetchUpstreamAsync().ConfigureAwait(false);
        var refs = await LocalRefsAsync(("refs/heads/", "refs/heads/"), ("refs/tags/", "refs/tags/")).ConfigureAwait(false);
        UpstreamSnapshots.Set(key, refs);
        return (refs, null);
    }

    /// <summary>
    /// GitLab 当前的分支与标签：一次 fetch 取进比对用的命名空间（引用全取，对象只取本机缺的），
    /// 再从缓存里读——和读上游一样，不用再单独 ls-remote 一遍。被 403 拒绝时原样抛出，由调用方改走试推。
    /// </summary>
    private async Task<Dictionary<string, string>> ReadGitLabAsync()
    {
        await GitAsync("fetch", "--force", "--prune", _gitlabUrl,
            $"+refs/heads/*:{ComparePrefix}heads/*", $"+refs/tags/*:{ComparePrefix}tags/*").ConfigureAwait(false);
        return await LocalRefsAsync((ComparePrefix + "heads/", "refs/heads/"), (ComparePrefix + "tags/", "refs/tags/")).ConfigureAwait(false);
    }

    /// <summary>取上游的分支与标签进本地缓存（按引用说明显式给，缓存里不配远程，凭据不落盘）。</summary>
    private async Task FetchUpstreamAsync()
    {
        _ctx.Report("读取上游的分支、标签和新对象", 0);
        await GitAsync("fetch", "--force", "--prune", "--prune-tags", "--progress", _upstreamUrl,
            "+refs/heads/*:refs/heads/*", "+refs/tags/*:refs/tags/*").ConfigureAwait(false);
    }

    /// <summary>
    /// 本机缓存里的引用 → 对象 ID（刚 fetch 过就等于远端的）。每项给"匹配的引用前缀"和"键里要换成的前缀"：
    /// GitLab 的引用存放在比对命名空间下（refs/tool/gitlab/heads/x），键要换回远端原来的写法（refs/heads/x）。
    /// </summary>
    private async Task<Dictionary<string, string>> LocalRefsAsync(params (string Pattern, string MapTo)[] specs)
    {
        var result = await GitCommandLine.RunAsync(_cacheDir,
            ["for-each-ref", "--format=%(objectname)%00%(refname)", .. specs.Select(s => s.Pattern)], _ctx, _ct).ConfigureAwait(false);
        if (!result.Ok)
            throw new GitOperationException(GitCommandLine.DescribeFailure("git for-each-ref", result));
        var refs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.TrimEnd('\r').IndexOf('\0');
            if (tab is not (40 or 64)) continue;
            var name = line[(tab + 1)..];
            foreach (var (pattern, mapTo) in specs)
            {
                if (!name.StartsWith(pattern, StringComparison.Ordinal)) continue;
                refs[mapTo + name[pattern.Length..]] = line[..tab];
                break;
            }
        }
        return refs;
    }

    /// <summary>GitLab 侧读取被 HTTP 403 拒绝（令牌没有 Code: Download）。</summary>
    private static readonly Regex GitReadDeniedPattern = new(@"returned error: 403\b", RegexOptions.Compiled);

    /// <summary>
    /// 令牌读不了 GitLab 仓库时的比对办法：git push --dry-run 只握手、不改动，却能逐个引用报出
    /// 已是最新 / 快进 / 新建 / 被拒（分叉，或标签已存在）。代价是看不到 GitLab 上多出来的分支（不能清理）、
    /// 不知道分叉分支上 GitLab 有多少独有提交、强制覆盖也拿不到旧提交做并发保护。
    /// 上游对象在调用前已经取进缓存，这里不再连上游。
    /// </summary>
    private async Task<SyncPlan> PlanByDryRunAsync(Dictionary<string, string> upstream)
    {
        _ctx.Report("比对 GitLab 现状（试推，不改动）");
        var applied = new Dictionary<string, char>(StringComparer.Ordinal);
        var failures = new List<(string Ref, string Reason)>();
        await Time("试推 GitLab", () => PushBatchesAsync(
            upstream.Keys.Select(r => (Spec: $"{r}:{r}", Ref: r, Forced: false, OldOid: (string?)null)),
            dryRun: true, applied, failures)).ConfigureAwait(false);

        // 被拒是我们要的信息（分叉 / 标签已存在）；其它失败（认证、网络）说明试推本身没成
        var hard = failures.Where(f => !f.Reason.Contains("rejected", StringComparison.OrdinalIgnoreCase)).ToList();
        if (hard.Count > 0)
            throw new GitOperationException($"试推 GitLab 失败（{hard[0].Ref}）：{hard[0].Reason}");

        var changes = new List<RefChange>();
        foreach (var (refName, newOid) in upstream.OrderBy(u => u.Key, StringComparer.Ordinal))
        {
            if (applied.TryGetValue(refName, out var flag))
            {
                changes.Add(new RefChange
                {
                    Ref = refName,
                    Kind = flag == '=' ? RefChangeKind.UpToDate : flag == '*' ? RefChangeKind.New : RefChangeKind.FastForward,
                    NewOid = newOid,
                });
            }
            else if (failures.Any(f => f.Ref == refName))
            {
                changes.Add(new RefChange
                {
                    Ref = refName,
                    Kind = refName.StartsWith("refs/tags/", StringComparison.Ordinal) ? RefChangeKind.TagMoved : RefChangeKind.Diverged,
                    NewOid = newOid,
                    GitLabOnlyCommits = -1,   // 未知：读不到 GitLab 的提交
                });
            }
        }
        return new SyncPlan
        {
            Changes = changes,
            UpstreamHeads = upstream.Keys.Count(k => k.StartsWith("refs/heads/", StringComparison.Ordinal)),
            UpstreamTags = upstream.Keys.Count(k => k.StartsWith("refs/tags/", StringComparison.Ordinal)),
            PushOnly = true,
            DefaultBranch = _defaultBranch,
            DefaultBranchOid = PickDefaultOid(upstream),
        };
    }

    /// <summary>
    /// 分批推送（命令行长度超限就拆成多次）；dryRun 时只试推。
    /// 强推的引用带 --force-with-lease：只覆盖计划时看到的那个提交，期间被别人改过就拒绝（试推比对拿不到旧提交，只能不加）。
    /// </summary>
    private async Task PushBatchesAsync(IEnumerable<(string Spec, string Ref, bool Forced, string? OldOid)> items, bool dryRun,
        Dictionary<string, char> applied, List<(string Ref, string Reason)> failures)
    {
        var all = items.ToList();
        var index = 0;
        while (index < all.Count)
        {
            var args = new List<string> { "push", "--porcelain", dryRun ? "--dry-run" : "--progress", _gitlabUrl };
            var expected = new List<string>();
            var chars = 0;
            int end;
            for (end = index; end < all.Count; end++)
            {
                var item = all[end];
                var lease = item.Forced && item.OldOid is not null ? $"--force-with-lease={item.Ref}:{item.OldOid}" : "";
                var spec = (item.Forced ? "+" : "") + item.Spec;
                if (end > index && chars + lease.Length + spec.Length > MaxSpecChars) break;
                if (lease.Length > 0) args.Add(lease);
                args.Add(spec);
                expected.Add(item.Ref);
                chars += lease.Length + spec.Length;
            }
            Collect(await GitCommandLine.RunAsync(_cacheDir, args, _ctx, _ct).ConfigureAwait(false), expected, applied, failures);
            index = end;
        }
    }

    /// <summary>按计划推送。强制覆盖与删除只在 <paramref name="confirmed"/> 为 true 时执行，否则只报告待确认。</summary>
    public async Task<SyncResult> ExecuteAsync(SyncPlan plan, SyncOptions options, bool confirmed, string projectPath)
    {
        var allowForce = options.Force && confirmed;
        var allowPrune = options.Prune && confirmed;

        // 强推的引用带 --force-with-lease：只覆盖计划时看到的那个提交，期间被别人改过就拒绝
        var push = plan.Changes
            .Where(c => c.Kind is RefChangeKind.New or RefChangeKind.FastForward
                        || (allowForce && (c.Kind is RefChangeKind.Diverged or RefChangeKind.TagMoved)))
            // 上游疑似已清库的分支（文件大量消失）必须等用户点过「确认继续」才推：快进同样会让 GitLab 上的文件不见。
            // 新分支在 GitLab 上没有东西可丢，不受此限。
            .Where(c => confirmed || c.Kind == RefChangeKind.New || c.Stats?.WipeSuspect != true)
            .Select(c => new
            {
                Change = c,
                Forced = allowForce && (c.Kind is RefChangeKind.Diverged or RefChangeKind.TagMoved),
            })
            .ToList();
        var prune = allowPrune
            ? plan.Changes.Where(c => c.Kind == RefChangeKind.GitLabOnly).ToList()
            : [];

        var applied = new Dictionary<string, char>(StringComparer.Ordinal);
        var failures = new List<(string Ref, string Reason)>();
        var pushWatch = Stopwatch.StartNew();

        if (push.Count > 0)
        {
            if (_syncLfs) await SyncLfsObjectsAsync(push.Select(p => p.Change)).ConfigureAwait(false);
            _ctx.Report("推送到 GitLab", 0);
            await PushBatchesAsync(
                push.Select(p => (Spec: $"{p.Change.Ref}:{p.Change.Ref}", Ref: p.Change.Ref, p.Forced, p.Change.OldOid)),
                dryRun: false, applied, failures).ConfigureAwait(false);
        }

        if (prune.Count > 0)
        {
            _ctx.Report("删除 GitLab 上游已删的引用");
            var refs = prune.Select(c => c.Ref).ToList();
            var index = 0;
            while (index < refs.Count)
            {
                var args = new List<string> { "push", "--porcelain", _gitlabUrl, "--delete" };
                var expected = new List<string>();
                var chars = 0;
                int end;
                for (end = index; end < refs.Count; end++)
                {
                    if (end > index && chars + refs[end].Length > MaxSpecChars) break;
                    args.Add(refs[end]);
                    expected.Add(refs[end]);
                    chars += refs[end].Length;
                }
                Collect(await GitCommandLine.RunAsync(_cacheDir, args, _ctx, _ct).ConfigureAwait(false), expected, applied, failures);
                index = end;
            }
        }
        _timings.Add(("推送", pushWatch.Elapsed.TotalSeconds));

        // 推送会改变 GitLab 的现状：缓存里比对用的那份 GitLab 状态、连同"刚读过远端"的标记一并作废，
        // 下一个只读任务重新读，免得把推送前的旧状态当成现状
        UpstreamSnapshots.Invalidate(_cacheDir + "|" + _upstreamUrl);

        return Compose(plan, options, projectPath, executed: true, applied, failures, confirmed);
    }

    /// <summary>把计划渲染成预览结果（不改 GitLab）。</summary>
    public SyncResult DescribePlan(SyncPlan plan, SyncOptions options, string projectPath) =>
        Compose(plan, options, projectPath, executed: false, new Dictionary<string, char>(StringComparer.Ordinal), [], confirmed: false);

    /// <summary>
    /// 整理更新日志：每个有变化的分支会同步过去哪些提交、文件怎么变，外加上游默认分支现有的文件。
    /// 只读本地缓存，不改 GitLab（给「更新日志」窗口用）。
    /// </summary>
    public async Task<ChangeLog> BuildChangeLogAsync(SyncPlan plan, string projectPath)
    {
        var branches = new List<BranchChangeLog>();
        foreach (var c in plan.Changes
                     .Where(c => !c.IsTag && c.Kind is RefChangeKind.FastForward or RefChangeKind.Diverged or RefChangeKind.New)
                     .OrderBy(c => c.Ref, StringComparer.Ordinal))
        {
            // 没有比对基准（新分支，或令牌读不了 GitLab 仓库）：只能列上游这个分支自己的最近提交和全部文件
            string? old = c.OldOid is { Length: > 0 } ? c.OldOid : null;
            var commits = await CommitsAsync(old is null ? c.NewOid : $"{old}..{c.NewOid}").ConfigureAwait(false);
            // 分支太多没逐个算提交数时这里补上（新分支没有基准，只能算列出来的这些）
            var commitTotal = c.IncomingCommits
                              ?? (old is null ? commits.Count : await CountCommitsAsync(from: c.NewOid, notIn: old).ConfigureAwait(false));
            if (old is not null && c.Kind == RefChangeKind.Diverged)
            {
                // 分叉：把 GitLab 一侧独有的提交也列出来（强制覆盖会丢掉它们）
                var gitLabSide = await CommitsAsync($"{c.NewOid}..{old}").ConfigureAwait(false);
                commits.AddRange(gitLabSide.Select(x => x with { GitLabSide = true }));
            }

            List<FileChange> all;
            if (old is null)
            {
                all = (await TreePathsAsync(c.NewOid).ConfigureAwait(false)).Select(p => new FileChange("", p)).ToList();
            }
            else if (_fileChanges.TryGetValue($"{old}..{c.NewOid}", out var cached))
            {
                all = cached;   // 算差异计划时已经拿过这份清单
            }
            else
            {
                all = await DiffFilesAsync(old, c.NewOid).ConfigureAwait(false);
            }
            branches.Add(new BranchChangeLog
            {
                Change = c,
                Commits = commits,
                Files = all.Take(ChangeLog.MaxListedFiles).ToList(),
                CommitTotal = commitTotal,
                FileTotal = all.Count,
            });
        }

        var upstreamPaths = plan.DefaultBranchOid.Length > 0 ? await TreePathsAsync(plan.DefaultBranchOid).ConfigureAwait(false) : [];
        var defaultName = plan.DefaultBranch.Length > 0 ? plan.DefaultBranch
            : plan.Changes.FirstOrDefault(c => !c.IsTag)?.ShortName ?? "";
        return new ChangeLog
        {
            ProjectPath = projectPath,
            UpstreamUrl = UrlTools.ToWebUrl(UpstreamDisplay) ?? UrlTools.TrimDotGit(UpstreamDisplay),
            GitLabWebUrl = _gitlabWebUrl,
            DefaultBranch = defaultName,
            DefaultBranchOid = plan.DefaultBranchOid,
            Branches = branches,
            UpstreamFiles = upstreamPaths.Take(ChangeLog.MaxListedFiles).ToList(),
            UpstreamFileTotal = upstreamPaths.Count,
            PushOnly = plan.PushOnly,
        };
    }

    /// <summary>把某个提交的文件导出到本机文件夹（见 <see cref="TreeExport"/>）。</summary>
    public Task ExportAsync(string oid, string targetDir) =>
        TreeExport.ExportAsync(_cacheDir, oid, targetDir, _ctx, _ct);

    /// <summary>列出一个范围里的提交（最新的在前，最多 <see cref="MaxListedCommits"/> 个）。字段之间用 0x1F、提交之间用 0x1E 分隔。</summary>
    private async Task<List<CommitInfo>> CommitsAsync(string range)
    {
        var result = await GitCommandLine.RunAsync(_cacheDir,
        [
            "log", $"--max-count={MaxListedCommits}", "--date=format:%Y-%m-%d %H:%M",
            "--format=%h%x1f%ad%x1f%an%x1f%s%x1e", range,
        ], _ctx, _ct).ConfigureAwait(false);
        var list = new List<CommitInfo>();
        if (!result.Ok) return list;
        foreach (var record in result.StdOut.Split('\x1e'))
        {
            var fields = record.Trim('\r', '\n', '\uFEFF').Split('\x1f');
            if (fields.Length != 4 || fields[0].Length == 0) continue;
            list.Add(new CommitInfo(fields[0], fields[1], fields[2], fields[3]));
        }
        return list;
    }

    /// <summary>两个提交之间逐文件的变化（同 git diff --name-status，-z 分隔、识别改名）。</summary>
    private async Task<List<FileChange>> DiffFilesAsync(string oldOid, string newOid)
    {
        var result = await GitCommandLine.RunAsync(_cacheDir,
            ["diff", "--name-status", "--no-color", "-M", "-z", oldOid, newOid], _ctx, _ct).ConfigureAwait(false);
        return result.Ok ? ParseNameStatus(result.StdOut) : [];
    }

    private async Task<List<string>> TreePathsAsync(string oid)
    {
        var result = await GitCommandLine.RunAsync(_cacheDir, ["ls-tree", "-r", "--name-only", "-z", oid], _ctx, _ct).ConfigureAwait(false);
        return result.Ok
            ? result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList()
            : [];
    }

    /// <summary>
    /// Git LFS 对象随代码一起同步（做法同 bachp/git-mirror）：先取要推的提交用到的 LFS 对象进本地缓存，
    /// 再把缓存里的 LFS 对象全部推到 GitLab——必须排在 git push 之前，否则 GitLab 上的指针文件指向的对象还不存在。
    /// </summary>
    private async Task SyncLfsObjectsAsync(IEnumerable<RefChange> changes)
    {
        var commits = changes.Select(c => c.NewOid).Where(o => o.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        _ctx.Report("获取上游 LFS 对象", 0);
        var index = 0;
        while (index < commits.Count)
        {
            // 裸仓库缓存里没有配置远程：用 -c 临时指给 git-lfs（不落盘，凭据不会写进缓存仓库的配置）。
            // 必须按提交逐个指定——不带引用的 lfs fetch 在裸仓库里什么都不取。
            var args = new List<string> { "-c", $"remote.origin.url={_upstreamUrl}", "lfs", "fetch", "origin" };
            var chars = 0;
            int end;
            for (end = index; end < commits.Count; end++)
            {
                if (end > index && chars + commits[end].Length > MaxSpecChars) break;
                args.Add(commits[end]);
                chars += commits[end].Length;
            }
            await GitAsync([.. args]).ConfigureAwait(false);
            index = end;
        }

        _ctx.Report("推送 LFS 对象到 GitLab", 0);
        await GitAsync("lfs", "push", _gitlabUrl, "--all").ConfigureAwait(false);
    }

    // ===== 内部 =====

    private async Task<GitCommandResult> GitAsync(params string[] args)
    {
        var result = await GitCommandLine.RunAsync(_cacheDir, args, _ctx, _ct).ConfigureAwait(false);
        if (!result.Ok)
            throw new GitOperationException(GitCommandLine.DescribeFailure($"git {args[0]}", result));
        return result;
    }

    /// <summary>ancestor 是否在 descendant 的历史里（退出码 0=是；非 0 一律按不是处理）。</summary>
    private async Task<bool> IsAncestorAsync(string ancestor, string descendant) =>
        (await GitCommandLine.RunAsync(_cacheDir, ["merge-base", "--is-ancestor", ancestor, descendant], _ctx, _ct).ConfigureAwait(false)).Ok;

    /// <summary>from 可达、notIn 不可达的提交数（= GitLab 一侧独有的提交）。</summary>
    private async Task<int> CountCommitsAsync(string from, string notIn)
    {
        var result = await GitCommandLine.RunAsync(_cacheDir, ["rev-list", "--count", from, "^" + notIn], _ctx, _ct).ConfigureAwait(false);
        return result.Ok && int.TryParse(result.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
            ? count : 0;
    }

    /// <summary>汇总一批 push 的结果：输出里没有对应行的引用按失败处理。</summary>
    private static void Collect(GitCommandResult result, IReadOnlyList<string> expected,
        Dictionary<string, char> applied, List<(string Ref, string Reason)> failures)
    {
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (flag, to, summary) in GitCommandLine.ParsePushPorcelain(result.StdOut))
        {
            reported.Add(to);
            if (flag == '!') failures.Add((to, summary));
            else applied[to] = flag;
        }
        foreach (var to in expected)
        {
            if (reported.Contains(to)) continue;
            var errorLine = result.StdErr.Split('\n')
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith("error:", StringComparison.Ordinal) || l.StartsWith("fatal:", StringComparison.Ordinal));
            var reason = errorLine is null ? "git 未完成推送" : errorLine[(errorLine.IndexOf(':') + 1)..].Trim();
            failures.Add((to, reason));
        }
    }

    /// <summary>按显示宽度补空格到 width 列（CJK 全角算 2）。</summary>
    private static string Pad(string text, int width)
    {
        var used = 0;
        foreach (var ch in text) used += ch >= 0x2E80 ? 2 : 1;
        return used >= width ? text + " " : text + new string(' ', width - used);
    }

    private static string Short(string oid) => oid.Length > 7 ? oid[..7] : oid;

    /// <summary>解析 git diff --name-status -z：状态与路径依次用 0 分隔（改名的条目多一个原路径）。</summary>
    public static List<FileChange> ParseNameStatus(string output)
    {
        var list = new List<FileChange>();
        var parts = output.Split('\0');
        for (var i = 0; i + 1 < parts.Length;)
        {
            var status = parts[i++];
            var path = parts[i++];
            if (status.Length == 0) continue;
            string? oldPath = null;
            if (status[0] is 'R' or 'C' && i < parts.Length)
            {
                oldPath = path;
                path = parts[i++];
            }
            list.Add(new FileChange(status, path, oldPath));
        }
        return list;
    }

    /// <summary>解析 git diff --shortstat 里的行数（" 3 files changed, 10 insertions(+), 1200 deletions(-)"）。</summary>
    public static (int Insertions, int Deletions) ParseShortstat(string output)
    {
        var insert = ShortstatInsertion.Match(output);
        var delete = ShortstatDeletion.Match(output);
        return (insert.Success ? int.Parse(insert.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
                delete.Success ? int.Parse(delete.Groups[1].Value, CultureInfo.InvariantCulture) : 0);
    }

    private static readonly Regex ShortstatInsertion = new(@"(\d+) insertions?\(\+\)", RegexOptions.Compiled);
    private static readonly Regex ShortstatDeletion = new(@"(\d+) deletions?\(-\)", RegexOptions.Compiled);

    /// <summary>
    /// 算一次快进 / 强制覆盖会带过去什么：多出的提交数与文件差异。拿不到对象（提交没进缓存等）就返回 null，不影响同步。
    /// 分支特别多的仓库不逐个算（默认分支除外），免得拖慢同步。
    /// </summary>
    private async Task<(int? Commits, FileChangeStats? Stats)> AnalyzeAsync(string oldOid, string newOid, string refName)
    {
        if (refName != "refs/heads/" + _defaultBranch)
        {
            if (_analyzedBranches >= MaxAnalyzedBranches) return (null, null);
            _analyzedBranches++;
        }
        try
        {
            var count = await GitCommandLine.RunAsync(_cacheDir, ["rev-list", "--count", $"{oldOid}..{newOid}"], _ctx, _ct).ConfigureAwait(false);
            var files = await GitCommandLine.RunAsync(_cacheDir, ["diff", "--name-status", "--no-color", "-M", "-z", oldOid, newOid], _ctx, _ct).ConfigureAwait(false);
            var stat = await GitCommandLine.RunAsync(_cacheDir, ["diff", "--shortstat", "--no-color", "-M", oldOid, newOid], _ctx, _ct).ConfigureAwait(false);
            if (!count.Ok || !files.Ok || !stat.Ok) return (null, null);
            var changes = ParseNameStatus(files.StdOut);
            var before = await TreePathsAsync(oldOid).ConfigureAwait(false);
            var after = await TreePathsAsync(newOid).ConfigureAwait(false);
            _fileChanges[$"{oldOid}..{newOid}"] = changes;
            return (
                int.TryParse(count.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null,
                FileChangeStats.From(changes, ParseShortstat(stat.StdOut), before.Count, after.Count));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (GitOperationException)
        {
            // 超时之类：分析不出来就不显示，同步照常
            return (null, null);
        }
    }

    /// <summary>沿用远端状态时在明细里说明一声：只读任务短时间内不重复连远端，要最新的点「开始同步」。</summary>
    private static string AgeNote(SyncPlan plan) =>
        plan.ReusedStateSeconds is { } age
            ? $"；沿用 {age} 秒前读到的上游与 GitLab 状态——只读任务 2 分钟内不重复连远端，「开始同步」总是读最新的"
            : "";

    /// <summary>把计划与执行情况拼成摘要 + 明细（预览与真正执行共用同一套渲染）。</summary>
    private SyncResult Compose(SyncPlan plan, SyncOptions options, string projectPath, bool executed,
        Dictionary<string, char> applied, List<(string Ref, string Reason)> failures, bool confirmed)
    {
        var failureReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (refName, reason) in failures) failureReasons[refName] = reason;

        var sb = new StringBuilder();
        sb.AppendLine($"上游 {UpstreamDisplay}（分支 {plan.UpstreamHeads} · 标签 {plan.UpstreamTags}{AgeNote(plan)}）→ GitLab {GitLabDisplay}{(_syncLfs ? "（含 Git LFS 对象）" : "")}");
        if (plan.PushOnly)
            // 说清是可选项、不影响同步：写成"缺 xxx"会被读成令牌不行（同测试连接里那句"缺 User: Read"的教训）
            sb.AppendLine("ℹ 令牌只能推送、读不了 GitLab 仓库（没带可选项 Code: Download，不影响同步）：差异靠试推探明，看不到 GitLab 上多出来的分支，强制覆盖也没有并发保护");
        // GitLab 独有提交数：<0 = 未知（试推比对读不到 GitLab 的提交）
        string Lost(int count) => count > 0 ? $"（GitLab 独有 {count} 个提交已丢弃）" : count < 0 ? "（GitLab 一侧的独有提交已丢弃，数量未知）" : "";
        string WouldLose(int count) => count > 0 ? $"（GitLab 独有 {count} 个提交，确认后丢弃）" : count < 0 ? "（GitLab 一侧的独有提交确认后会丢弃，数量未知）" : "（确认后覆盖）";
        string Only(int count) => count > 0 ? $"（GitLab 独有 {count} 个提交）" : count < 0 ? "（GitLab 独有的提交数未知：令牌读不了 GitLab 仓库）" : "";
        // 快进 / 覆盖会带过去什么：提交数与文件增删（试推比对、分支太多没逐个算时就不显示）
        string Stats(RefChange c) => c.Stats is { } s
            ? $"  （{c.IncomingCommits?.ToString(CultureInfo.InvariantCulture) ?? "?"} 个提交 · {s.Brief}）"
            : c.IncomingCommits is { } n ? $"  （{n} 个提交）" : "";
        string Wipe(FileChangeStats s) => $"  ⚠ {s.WipeText}";
        int newBranches = 0, fastForwards = 0, forced = 0, newTags = 0, movedTags = 0, deleted = 0;
        int pendingForce = 0, skippedForce = 0, pendingPrune = 0, skippedPrune = 0, pendingWipe = 0, upToDate = 0, failed = 0;
        var pendingWipeNames = new List<string>();

        foreach (var c in plan.Changes.OrderBy(c => c.IsTag).ThenBy(c => c.Ref, StringComparer.Ordinal))
        {
            if (c.Kind == RefChangeKind.UpToDate)
            {
                upToDate++;
                continue;
            }
            var pad = Pad(c.ShortName, 30);
            var oids = c.OldOid is null ? "" : $"{Short(c.OldOid)} → {Short(c.NewOid)}";
            var wipe = c.Stats is { WipeSuspect: true } wipeStats ? Wipe(wipeStats) : "";
            if (executed && failureReasons.TryGetValue(c.Ref, out var reason))
            {
                failed++;
                sb.AppendLine(Pad("✘ 推送失败", 13) + pad + reason);
                continue;
            }

            switch (c.Kind)
            {
                case RefChangeKind.New:
                    if (c.IsTag) newTags++; else newBranches++;
                    sb.AppendLine(Pad(executed ? (c.IsTag ? "＋ 新标签" : "＋ 新分支")
                                    : (c.IsTag ? "＋ 将新增标签" : "＋ 将新增分支"), 13) + pad);
                    break;

                case RefChangeKind.FastForward:
                    if (executed && !confirmed && wipe.Length > 0)
                    {
                        // 第一轮不推：上游的文件几乎没了，等用户看过更新日志、点「确认继续」
                        pendingWipe++;
                        pendingWipeNames.Add(c.ShortName);
                        sb.AppendLine(Pad("△ 待确认清库", 13) + pad + oids + Stats(c) + wipe);
                    }
                    else
                    {
                        fastForwards++;
                        sb.AppendLine(Pad(executed ? "↑ 快进" : "↑ 将快进", 13) + pad + oids + Stats(c)
                                      + (wipe.Length > 0 && executed ? "  （已确认）" : wipe));
                    }
                    break;

                case RefChangeKind.Diverged:
                case RefChangeKind.TagMoved:
                {
                    var onlyCommits = Only(c.GitLabOnlyCommits);
                    if (applied.TryGetValue(c.Ref, out var forcedFlag) && forcedFlag == '=')
                    {
                        // 计划算完之后别人已经把它改成了和上游一样：不用再覆盖
                        upToDate++;
                    }
                    else if (applied.ContainsKey(c.Ref))
                    {
                        if (c.IsTag) movedTags++; else forced++;
                        sb.AppendLine(Pad(c.IsTag ? "！ 标签重指" : "！ 强制覆盖", 13) + pad + oids + Stats(c) + Lost(c.GitLabOnlyCommits) + wipe);
                    }
                    else if (options.Force && executed)
                    {
                        // 勾了强制但还没确认：这一轮不动，等用户点「确认继续」
                        pendingForce++;
                        sb.AppendLine(Pad("△ 待确认强推", 13) + pad + oids + Stats(c) + WouldLose(c.GitLabOnlyCommits) + wipe);
                    }
                    else if (options.Force)
                    {
                        pendingForce++;
                        sb.AppendLine(Pad("！ 将强推", 13) + pad + oids + Stats(c) + onlyCommits + "（需确认）" + wipe);
                    }
                    else
                    {
                        skippedForce++;
                        sb.AppendLine(Pad(c.IsTag ? "△ 标签已重指" : "△ 分叉未更新", 13) + pad + oids + Stats(c) + onlyCommits + wipe);
                    }
                    break;
                }

                case RefChangeKind.GitLabOnly:
                {
                    if (applied.TryGetValue(c.Ref, out var deletedFlag) && deletedFlag == '=')
                    {
                        // 计划算完之后别人已经删掉了
                        upToDate++;
                    }
                    else if (applied.ContainsKey(c.Ref))
                    {
                        deleted++;
                        sb.AppendLine(Pad("－ 已删除", 13) + pad + "（上游已删除）");
                    }
                    else if (options.Prune && executed)
                    {
                        pendingPrune++;
                        sb.AppendLine(Pad("－ 待确认删除", 13) + pad + "上游已删除，确认后删除");
                    }
                    else if (options.Prune)
                    {
                        pendingPrune++;
                        sb.AppendLine(Pad("－ 将删除", 13) + pad + "上游已删除（需确认）");
                    }
                    else
                    {
                        skippedPrune++;
                        sb.AppendLine(Pad("－ 远端多余", 13) + pad + "上游已删除，不会删除");
                    }
                    break;
                }
            }
        }

        var done = new List<string>();
        if (newBranches > 0) done.Add($"新分支 {newBranches}");
        if (fastForwards > 0) done.Add($"快进 {fastForwards}");
        if (forced > 0) done.Add($"强制覆盖 {forced}");
        if (newTags > 0) done.Add($"新标签 {newTags}");
        if (movedTags > 0) done.Add($"标签重指 {movedTags}");
        if (deleted > 0) done.Add($"已删除 {deleted}");
        var doneText = string.Join(" · ", done);

        var pending = new List<string>();
        if (pendingForce > 0) pending.Add($"{pendingForce} 个分叉分支/重指标签待确认强制覆盖");
        if (pendingPrune > 0) pending.Add($"{pendingPrune} 个 GitLab 独有引用待确认删除");
        if (pendingWipe > 0) pending.Add($"{pendingWipe} 个分支（{string.Join("、", pendingWipeNames)}）疑似上游已清库，待确认后才会推送");
        var skipped = new List<string>();
        if (skippedForce > 0) skipped.Add($"{skippedForce} 个分支/标签与上游不一致未更新（勾选「强制覆盖分叉分支」可覆盖）");
        if (skippedPrune > 0) skipped.Add($"{skippedPrune} 个 GitLab 独有引用未处理（勾选「删除上游已删引用」可清理）");
        if (!executed)
        {
            // 预览里快进是"直接推"的：疑似上游已清库时要在摘要里说出来，别等真同步才发现
            var wiped = plan.Changes.Where(c => c.Stats is { WipeSuspect: true } && c.Kind is RefChangeKind.FastForward).Select(c => c.ShortName).ToList();
            if (wiped.Count > 0) pending.Add($"⚠ {string.Join("、", wiped)} 疑似上游已清库（文件大量消失），同步前请先看「更新日志」");
        }
        var notes = string.Join("；", pending.Concat(skipped));

        // 最后一行是各阶段耗时：慢在网络还是本地比对 / 推送，一眼能看出来
        var detail = sb.ToString().TrimEnd()
                     + (_timings.Count == 0 ? ""
                        : $"{Environment.NewLine}⏱ 耗时 {_timings.Sum(t => t.Seconds):0.0} 秒：{TimingLine}");
        var head = $"{projectPath}：";
        SyncResult Make(string summary, bool success = false, bool upToDateFlag = false) => new()
        {
            Summary = summary,
            Detail = detail,
            Success = success,
            UpToDate = upToDateFlag,
            PendingForce = pendingForce > 0 && executed,
            PendingPrune = pendingPrune > 0 && executed,
            PendingWipe = pendingWipe > 0 && executed,
            Preview = !executed,
            EngineText = "本机中转",
        };

        if (!executed)
            return Make($"🔍 预览 {head}{(done.Count > 0 ? "将 " + doneText : "没有需要新增或更新的引用")}"
                        + (notes.Length > 0 ? "；" + notes : ""), success: true);

        if (failed > 0)
        {
            var first = failures.OrderBy(f => f.Ref, StringComparer.Ordinal).First().Reason;
            return Make($"✘ {head}{(done.Count > 0 ? doneText + "；" : "")}{failed} 个引用推送失败（{first}）");
        }
        if (pending.Count > 0)
            return Make($"△ {head}{(done.Count > 0 ? doneText + "；" : "无变更；")}{notes}——点「确认继续」执行");
        if (skipped.Count > 0)
            return Make($"△ {head}{(done.Count > 0 ? doneText : "无变更")}；{notes}", success: true);
        if (done.Count == 0)
            return Make($"= {head}已是最新（上游分支 {plan.UpstreamHeads} · 标签 {plan.UpstreamTags}）", success: true, upToDateFlag: true);
        return Make($"✔ {head}{doneText}", success: true);
    }
}
