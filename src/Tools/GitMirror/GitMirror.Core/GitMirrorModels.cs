using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GitMirror.Core;

/// <summary>同步引擎。</summary>
public enum SyncEngine
{
    /// <summary>自动：项目已是 GitLab 托管的拉取镜像 → 原生「立即更新」；否则本机中转。</summary>
    Auto,

    /// <summary>本机中转：本机 git 从上游取对象再推到 GitLab（任何 GitLab 版本与许可都可用）。</summary>
    Relay,

    /// <summary>GitLab 原生拉取镜像：由 GitLab 服务器自己去上游拉（Premium / Ultimate）。</summary>
    Native,
}

/// <summary>上游地址的来源（界面标注用）。</summary>
public enum UpstreamSource
{
    /// <summary>未识别到上游。</summary>
    None,

    /// <summary>GitLab 记录的导入源（项目由「仓库 URL」导入时保存）。</summary>
    ImportUrl,

    /// <summary>项目描述里写的 origin（与 bachp/git-mirror 的约定一致：描述是 YAML，含 origin: 字段）。</summary>
    Description,

    /// <summary>本工具保存的手工覆盖。</summary>
    Override,

    /// <summary>按站点「上游 URL 模板」推测。</summary>
    Template,
}

/// <summary>往 GitLab 推送代码的方式。</summary>
public enum PushTransport
{
    /// <summary>HTTPS + 站点访问令牌（默认；令牌要有 Code: Push 权限或 api / write_repository 范围）。</summary>
    Token,

    /// <summary>SSH，用本机的 SSH 密钥（同 bachp/git-mirror 的默认做法，不占用令牌的推送权限）。</summary>
    Ssh,
}

/// <summary>同步选项。</summary>
public sealed class SyncOptions
{
    /// <summary>上游与 GitLab 分叉时以上游为准强制覆盖（破坏性，需二次确认）。</summary>
    public bool Force { get; set; }

    /// <summary>删除 GitLab 上上游已不存在的分支/标签（破坏性，需二次确认）。</summary>
    public bool Prune { get; set; }
}

/// <summary>某个项目的手工上游地址（覆盖 GitLab 记录的导入源）。</summary>
public sealed class GitMirrorOverride
{
    public int ProjectId { get; set; }
    public string UpstreamUrl { get; set; } = "";
}

/// <summary>
/// 一个 GitLab 站点（实例地址 + 访问令牌 + 同步偏好）。
/// 令牌明文存本地 JSON，注意保管。
/// </summary>
public sealed class GitMirrorSite
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";

    /// <summary>GitLab 个人/项目访问令牌（范围 api；推送代码需要项目维护者及以上权限）。</summary>
    public string Token { get; set; } = "";

    /// <summary>GitHub 令牌（可选；上游是私有仓库时用于读取）。</summary>
    public string GitHubToken { get; set; } = "";

    /// <summary>
    /// 访问 GitHub 用的 HTTP 代理：留空 = 沿用 Windows 系统代理（Clash 等的「系统代理」开关）；
    /// 填 direct = 直连；否则填代理地址（如 http://127.0.0.1:7890）。只对 github.com 生效，GitLab 不走它。
    /// </summary>
    public string GitHubProxy { get; set; } = "";

    public SyncEngine Engine { get; set; } = SyncEngine.Auto;

    /// <summary>往 GitLab 推送代码走 HTTPS 令牌还是 SSH。</summary>
    public PushTransport PushTransport { get; set; } = PushTransport.Token;

    /// <summary>连同 Git LFS 对象一起同步（需要本机装有 git-lfs）。</summary>
    public bool SyncLfs { get; set; }

    /// <summary>内网自签名证书时跳过 TLS 校验。</summary>
    public bool IgnoreTlsErrors { get; set; }

    public bool ForceByDefault { get; set; }
    public bool PruneByDefault { get; set; }

    /// <summary>
    /// 上游 URL 模板（可选）：项目没有导入源记录、描述里也没写 origin 时按模板推测上游。
    /// 占位符：{namespace}（上级路径，如 team/a）· {project}（项目路径名）· {path}（完整路径）· {id}。
    /// </summary>
    public string UpstreamTemplate { get; set; } = "";

    public List<GitMirrorOverride> Overrides { get; set; } = [];

    public static string EngineText(SyncEngine engine) => engine switch
    {
        SyncEngine.Relay => "本机中转",
        SyncEngine.Native => "GitLab 原生镜像",
        _ => "自动",
    };

    public static string TransportText(PushTransport transport) => transport switch
    {
        PushTransport.Ssh => "SSH 密钥",
        _ => "HTTPS 令牌",
    };
}

/// <summary>
/// GitLab 项目（API 实体里本工具用到的字段）。
/// <see cref="ImportUrl"/> 可能内嵌 用户名:令牌——禁止直接显示或记录，一律先经 <see cref="UrlTools.ScrubCredentials"/>。
/// </summary>
public sealed class GitLabProject
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string PathWithNamespace { get; set; } = "";
    public string WebUrl { get; set; } = "";
    public string HttpUrlToRepo { get; set; } = "";

    /// <summary>SSH 克隆地址（推送方式选 SSH 时用它）。</summary>
    public string SshUrlToRepo { get; set; } = "";

    /// <summary>项目描述（可能按 bachp/git-mirror 的约定写着 origin）。</summary>
    public string Description { get; set; } = "";
    public string DefaultBranch { get; set; } = "";
    public string? ImportUrl { get; set; }
    public string? ImportType { get; set; }
    public string ImportStatus { get; set; } = "";

    /// <summary>最近一次导入/镜像的错误（GitLab 只对维护者及以上返回）。</summary>
    public string? ImportError { get; set; }

    /// <summary>已计划删除的日期（GitLab.com 上删除项目先标记、保留一段时间）：这种项目只读，不同步。</summary>
    public string? MarkedForDeletionOn { get; set; }

    /// <summary>GitLab 回报的拉取镜像开关（许可生效才为 true，见 EE project.rb 的 mirror 方法）。</summary>
    public bool Mirror { get; set; }
    public bool MirrorOverwritesDivergedBranches { get; set; }
    public bool EmptyRepo { get; set; }

    /// <summary>当前令牌持有人在项目的最高访问级别（10 访客 / 20 报告者 / 30 开发者 / 40 维护者 / 50 所有者；0 = 未知）。</summary>
    public int AccessLevel { get; set; }
    public DateTime? LastActivityAt { get; set; }

    public string AccessLevelText => AccessLevel switch
    {
        >= 50 => "所有者",
        >= 40 => "维护者",
        >= 30 => "开发者",
        >= 20 => "报告者",
        > 0 => "访客",
        _ => "",
    };
}

/// <summary>同步结果（任何引擎）。</summary>
public sealed class SyncResult
{
    /// <summary>一行摘要：✔ 成功 / △ 部分完成或需确认 / = 已是最新 / ✘ 失败 / 🔍 预览。</summary>
    public required string Summary { get; init; }

    /// <summary>多行明细（界面结果区与同步记录用）。</summary>
    public string Detail { get; init; } = "";

    public bool Success { get; init; }
    public bool UpToDate { get; init; }
    public bool Canceled { get; init; }

    /// <summary>有分叉分支/重指标签等待用户确认后才会强制覆盖。</summary>
    public bool PendingForce { get; init; }

    /// <summary>有 GitLab 独有引用等待用户确认后才会删除。</summary>
    public bool PendingPrune { get; init; }

    /// <summary>有疑似「上游已清库」的分支（文件大量消失）等用户看过更新日志、确认后才会推送。</summary>
    public bool PendingWipe { get; init; }

    /// <summary>仅预览（没有改动 GitLab）。</summary>
    public bool Preview { get; init; }

    public string EngineText { get; init; } = "";
}

/// <summary>一条同步任务（队列中的一项；同一个项目的任务串行执行）。</summary>
public sealed class SyncJob
{
    public required string SiteId { get; init; }
    public required int ProjectId { get; init; }
    public required string ProjectPath { get; init; }
    public SyncOptions Options { get; init; } = new();

    /// <summary>只计算差异计划，不改 GitLab。</summary>
    public bool PreviewOnly { get; init; }

    /// <summary>
    /// 只整理更新内容（会同步过去的提交、文件变化、上游现有文件），不改 GitLab。
    /// 结果只给「更新日志」窗口用，不占用这个项目在列表里的同步状态。
    /// </summary>
    public bool AnalyzeOnly { get; init; }

    /// <summary>用户已确认破坏性操作（强制覆盖 / 删除 / 推送疑似清库的分支）。</summary>
    public bool Confirmed { get; init; }

    /// <summary>
    /// 项目列表里已有的项目信息。只读任务（预览 / 更新日志）直接用它，省一次 GitLab 接口调用；
    /// 同步要推代码，运行时总会现读，不用这个。
    /// </summary>
    public GitLabProject? KnownProject { get; init; }
}

/// <summary>任务结束事件。</summary>
public sealed class SyncJobOutcome
{
    public required SyncJob Job { get; init; }
    public required SyncResult Result { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;

    /// <summary>整理更新内容（<see cref="SyncJob.AnalyzeOnly"/>）的任务产出的更新日志；其它任务为 null。</summary>
    public ChangeLog? ChangeLog { get; init; }
}

/// <summary>进度事件（后台线程触发，订阅方自行调度到界面线程）。</summary>
public sealed class SyncProgress
{
    public required int ProjectId { get; init; }
    public required string ProjectPath { get; init; }
    public required string Stage { get; init; }
    public int? Percent { get; init; }
}

/// <summary>同步记录类别（卡片着色用）。</summary>
public enum GitMirrorLogKind
{
    Done,
    Warn,
    Error,
    Info,
}

/// <summary>同步记录行：一次同步 / 预览 / 整理更新内容任务的结果，或一条操作说明。</summary>
public sealed class GitMirrorLogItem
{
    public DateTime Time { get; init; } = DateTime.Now;
    public GitMirrorLogKind Kind { get; init; }
    public required string Message { get; init; }

    /// <summary>明细（多行）：任务结果才有，操作说明没有。落库后再读回来，所以以前的记录也能看到明细。</summary>
    public string Detail { get; init; } = "";

    /// <summary>这条记录对应的任务（站点增删改之类的操作说明没有任务，为 null）。</summary>
    public SyncJob? Job { get; init; }

    /// <summary>任务结果：重启后按它恢复每个项目在列表里上次的同步状态。</summary>
    public SyncResult? Result { get; init; }

    /// <summary>记录会跨天保留，所以带上月日。</summary>
    public string TimeText => Time.ToString("MM-dd HH:mm:ss");

    public string Tag => Kind.ToString();
    public string KindText => Kind switch
    {
        GitMirrorLogKind.Done => "完成",
        GitMirrorLogKind.Warn => "待确认",
        GitMirrorLogKind.Error => "错误",
        _ => "系统",
    };

    /// <summary>记录全文（悬停与复制用）：时间、类别、摘要，有明细时附上明细。</summary>
    public string FullText =>
        $"{Time:yyyy-MM-dd HH:mm:ss}  {KindText}  {Message}" + (Detail.Length > 0 ? Environment.NewLine + Detail : "");
}

/// <summary>
/// 一次快进 / 强制覆盖会带来的文件变化（GitLab 现有提交与上游新提交之间的差异）。
/// 同步前先看它：上游删库只剩一个说明文件时，这里能一眼看出来。
/// </summary>
public sealed class FileChangeStats
{
    public int Added { get; init; }
    public int Deleted { get; init; }
    public int Modified { get; init; }
    public int Insertions { get; init; }
    public int Deletions { get; init; }

    /// <summary>变化前（GitLab 现有提交）的文件总数。</summary>
    public int FilesBefore { get; init; }

    /// <summary>变化后（上游新提交）的文件总数。</summary>
    public int FilesAfter { get; init; }

    public int ChangedFiles => Added + Deleted + Modified;

    /// <summary>
    /// 疑似上游已清库：原有文件至少 10 个，八成以上被删，剩下的不到原来的一半。
    /// 改名的文件不算删除（整目录搬家不会被误判）；正常的重构只会删掉一部分，不会触发。
    /// </summary>
    public bool WipeSuspect =>
        FilesBefore >= 10 && Deleted >= 8 && Deleted >= FilesBefore * 0.8 && FilesAfter <= FilesBefore * 0.6;

    /// <summary>一行摘要，如「12 个文件 +340 −1200」。</summary>
    public string Brief => $"{ChangedFiles} 个文件 +{Insertions} −{Deletions}";

    /// <summary>清库预警的说明，如「文件数 215 → 1，删除 214 个：上游疑似已清库」。</summary>
    public string WipeText => $"文件数 {FilesBefore} → {FilesAfter}，删除 {Deleted} 个：上游疑似已清库";

    internal static FileChangeStats From(IReadOnlyList<FileChange> files, (int Insertions, int Deletions) lines, int before, int after) => new()
    {
        Added = files.Count(f => f.Status.StartsWith('A')),
        Deleted = files.Count(f => f.Status.StartsWith('D')),
        Modified = files.Count(f => f.Status.StartsWith('M')),
        Insertions = lines.Insertions,
        Deletions = lines.Deletions,
        FilesBefore = before,
        FilesAfter = after,
    };
}

/// <summary>文件变化清单里的一条。状态同 git diff --name-status：A 新增 / D 删除 / M 修改 / R 改名（OldPath 是原路径）/ T 类型变化。</summary>
public sealed record FileChange(string Status, string Path, string? OldPath = null);

/// <summary>更新日志里的一个提交。GitLabSide = true 表示是 GitLab 一侧独有的提交（强制覆盖会丢掉）。</summary>
public sealed record CommitInfo(string Hash, string Time, string Author, string Subject, bool GitLabSide = false);

/// <summary>一个分支的更新内容（会同步过去的提交与文件变化）。</summary>
public sealed class BranchChangeLog
{
    public required RefChange Change { get; init; }
    public required List<CommitInfo> Commits { get; init; }
    public required List<FileChange> Files { get; init; }

    /// <summary>上游新增的提交总数（<see cref="Commits"/> 超出上限时只列出一部分）。</summary>
    public int CommitTotal { get; init; }

    /// <summary>文件总数（<see cref="Files"/> 超出上限时只列出一部分）。</summary>
    public int FileTotal { get; init; }

    /// <summary>分叉分支上 GitLab 一侧独有的提交数（&lt;0 = 未知）。</summary>
    public int GitLabOnlyCommits => Change.GitLabOnlyCommits;

    /// <summary>疑似上游已清库（原有文件几乎都没了）：同步过去之前要先确认有没有必要。</summary>
    public bool Wipe => Change.Stats?.WipeSuspect == true;

    public string KindText => Change.Kind switch
    {
        RefChangeKind.FastForward => "快进",
        RefChangeKind.Diverged => "分叉",
        RefChangeKind.New => "新分支",
        _ => Change.Kind.ToString(),
    };

    /// <summary>同步记录里的一行说明。</summary>
    public string DescribeLine()
    {
        var pad = Change.ShortName.PadRight(30);
        var files = Change.Stats is { } stats ? stats.Brief : $"{FileTotal} 个文件";
        var total = GitLabOnlyCommits > 0 ? $"{CommitTotal} 个提交（另有 GitLab 独有 {GitLabOnlyCommits} 个）" : $"{CommitTotal} 个提交";
        return $"{pad}{KindText} · {total} · {files}"
               + (Change.Stats is { WipeSuspect: true } wipe ? $"  ⚠ {wipe.WipeText}" : "");
    }
}

/// <summary>一次「整理更新内容」的结果：各分支的更新内容 + 上游默认分支现有的文件。</summary>
public sealed class ChangeLog
{
    public required string ProjectPath { get; init; }

    /// <summary>上游地址（不含凭据），可以点开在浏览器里看。</summary>
    public required string UpstreamUrl { get; init; }

    /// <summary>GitLab 项目页面地址。</summary>
    public required string GitLabWebUrl { get; init; }

    /// <summary>上游默认分支名。</summary>
    public required string DefaultBranch { get; init; }

    /// <summary>上游默认分支当前的提交；导出文件时用（算不出为空串）。</summary>
    public string DefaultBranchOid { get; init; } = "";

    /// <summary>有变化的分支（不含标签与 GitLab 独有的引用）。</summary>
    public required List<BranchChangeLog> Branches { get; init; }

    /// <summary>上游默认分支现有的文件（最多列出 <see cref="MaxListedFiles"/> 个）。</summary>
    public required List<string> UpstreamFiles { get; init; }
    public int UpstreamFileTotal { get; init; }

    /// <summary>令牌读不了 GitLab 仓库：看不出会同步过去哪些提交，只能列上游自己的。</summary>
    public bool PushOnly { get; init; }

    public const int MaxListedFiles = 5000;

    /// <summary>整理成同步记录里的一条（摘要一行 + 每个分支一行明细；extraLine 接在明细最后，比如各阶段耗时）。</summary>
    public SyncResult ToResult(string? extraLine = null)
    {
        var sb = new StringBuilder();
        foreach (var branch in Branches) sb.AppendLine(branch.DescribeLine());
        if (!string.IsNullOrEmpty(extraLine)) sb.AppendLine(extraLine);
        var wipes = Branches.Count(b => b.Change.Stats is { WipeSuspect: true });
        var summary = Branches.Count == 0
            ? $"📜 {ProjectPath}：与上游一致，没有需要同步的变化"
            : $"📜 {ProjectPath}：{Branches.Count} 个分支有更新，共 {Branches.Sum(b => b.CommitTotal)} 个提交"
              + (wipes > 0 ? $"；⚠ {wipes} 个分支疑似上游已清库" : "");
        return new SyncResult
        {
            Summary = summary,
            Detail = sb.ToString().TrimEnd(),
            Success = true,
            Preview = true,
            EngineText = "本机中转",
        };
    }
}

/// <summary>站点文件持久化用的序列化选项（读写必须同一套，见 AGENTS.md 踩坑 12）。</summary>
internal static class GitMirrorJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
