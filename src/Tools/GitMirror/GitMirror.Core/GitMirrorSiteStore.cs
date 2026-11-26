using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Toolkit.Shell.Storage;

namespace GitMirror.Core;

/// <summary>
/// 站点持久化：%LOCALAPPDATA%\SystemToolkit\gitmirror-sites.json。
/// 静态类：与界面无关，工具视图与同步运行时共用同一份数据。
/// </summary>
public static class GitMirrorSiteStore
{
    private static readonly object _sync = new();
    private static List<GitMirrorSite> _sites = [];

    /// <summary>站点增删改时触发（UI 刷新）。</summary>
    public static event Action? Changed;

    private static string BaseDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemToolkit");

    private static string StorePath => Path.Combine(BaseDir, "gitmirror-sites.json");

    /// <summary>本地裸仓库缓存根目录（每个项目一个 &lt;站点Id&gt;-&lt;项目Id&gt;.git）。</summary>
    public static string CacheRoot => Path.Combine(BaseDir, "gitmirror", "cache");

    /// <summary>
    /// 「导出上游文件」落在这里（每个项目一个 &lt;站点Id&gt;-&lt;项目Id&gt; 文件夹，里面是能直接打开的文件）。
    /// 缓存是裸仓库、只有 git 对象，所以想在本机翻文件要靠这里的导出。
    /// </summary>
    public static string ExportRoot => Path.Combine(BaseDir, "gitmirror", "export");

    static GitMirrorSiteStore()
    {
        try
        {
            if (File.Exists(StorePath)
                && JsonSerializer.Deserialize<List<GitMirrorSite>>(File.ReadAllText(StorePath), GitMirrorJson.Options) is { } data)
            {
                _sites = data;
            }
        }
        catch
        {
            // 文件损坏：备份后从空开始（避免后续保存把原数据永久覆盖）
            try { File.Copy(StorePath, StorePath + ".bad.bak", overwrite: true); } catch { }
        }
    }

    /// <summary>全部站点快照。</summary>
    public static IReadOnlyList<GitMirrorSite> Sites
    {
        get { lock (_sync) return _sites.ToArray(); }
    }

    public static GitMirrorSite? Find(string idOrName)
    {
        lock (_sync) return _sites.FirstOrDefault(s =>
            string.Equals(s.Id, idOrName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.Name, idOrName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>站点配置的深拷贝（界面编辑用，避免改到存储里的实例）。</summary>
    public static GitMirrorSite Clone(GitMirrorSite site) =>
        new()
        {
            Id = site.Id,
            Name = site.Name,
            BaseUrl = site.BaseUrl,
            Token = site.Token,
            GitHubToken = site.GitHubToken,
            GitHubProxy = site.GitHubProxy,
            Engine = site.Engine,
            PushTransport = site.PushTransport,
            SyncLfs = site.SyncLfs,
            IgnoreTlsErrors = site.IgnoreTlsErrors,
            ForceByDefault = site.ForceByDefault,
            PruneByDefault = site.PruneByDefault,
            UpstreamTemplate = site.UpstreamTemplate,
            Overrides = site.Overrides.Select(o => new GitMirrorOverride { ProjectId = o.ProjectId, UpstreamUrl = o.UpstreamUrl }).ToList(),
        };

    public static void Add(GitMirrorSite site)
    {
        lock (_sync)
        {
            if (_sites.Any(s => string.Equals(s.Name, site.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"站点名「{site.Name}」已存在");
            _sites.Add(site);
        }
        Save();
        Changed?.Invoke();
    }

    /// <summary>按 Id 把编辑后的配置写回存储（名称重复抛中文异常）。</summary>
    public static void Update(GitMirrorSite edited)
    {
        lock (_sync)
        {
            if (_sites.FirstOrDefault(s => s.Id == edited.Id) is not { } old)
                throw new InvalidOperationException("站点不存在（可能已被删除）");
            if (_sites.Any(s => s.Id != edited.Id && string.Equals(s.Name, edited.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"站点名「{edited.Name}」已存在");
            // 保留存储里实例的身份：运行中的任务按 Id 查找站点
            old.Name = edited.Name;
            old.BaseUrl = edited.BaseUrl;
            old.Token = edited.Token;
            old.GitHubToken = edited.GitHubToken;
            old.GitHubProxy = edited.GitHubProxy;
            old.Engine = edited.Engine;
            old.PushTransport = edited.PushTransport;
            old.SyncLfs = edited.SyncLfs;
            old.IgnoreTlsErrors = edited.IgnoreTlsErrors;
            old.ForceByDefault = edited.ForceByDefault;
            old.PruneByDefault = edited.PruneByDefault;
            old.UpstreamTemplate = edited.UpstreamTemplate;
        }
        Save();
        Changed?.Invoke();
    }

    public static void Remove(string id)
    {
        lock (_sync)
        {
            if (_sites.RemoveAll(s => s.Id == id) == 0) return;
        }
        Save();
        Changed?.Invoke();
    }

    /// <summary>保存某项目的手工上游地址（url 为空 = 清除覆盖）。</summary>
    public static void SetUpstreamOverride(string siteId, int projectId, string? url)
    {
        lock (_sync)
        {
            var site = _sites.FirstOrDefault(s => s.Id == siteId)
                ?? throw new InvalidOperationException("站点不存在（可能已被删除）");
            site.Overrides.RemoveAll(o => o.ProjectId == projectId);
            if (!string.IsNullOrWhiteSpace(url))
                site.Overrides.Add(new GitMirrorOverride { ProjectId = projectId, UpstreamUrl = url.Trim() });
        }
        Save();
        Changed?.Invoke();
    }

    /// <summary>本机裸仓库缓存与导出文件占用的总字节数。</summary>
    public static long CacheBytes() =>
        new[] { CacheRoot, ExportRoot }
            .Where(Directory.Exists)
            .Sum(root => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length));

    /// <summary>
    /// 删除全部本机裸仓库缓存和导出的上游文件；返回释放的字节数。有任务在跑时不允许清。
    /// 导出的是从上游拿来的副本，GitHub 与 GitLab 上都还在，不影响它们。
    /// </summary>
    public static long ClearCache()
    {
        if (GitMirrorRuntime.Instance.CurrentJob is not null)
            throw new InvalidOperationException("有同步任务正在执行：先点「停止」再清理缓存");
        long bytes = 0;
        foreach (var root in new[] { CacheRoot, ExportRoot })
        {
            if (Directory.Exists(root)) bytes += DeleteTree(root);
        }
        // 缓存没了，"刚读过的上游状态"也就没了对象可用：一并作废，下次任务重新连上游
        UpstreamSnapshots.Clear();
        return bytes;
    }

    /// <summary>
    /// 递归删除目录并返回其中文件的总字节数。
    /// git 把对象文件设成只读，Windows 上直接 Directory.Delete 会报未授权，所以先逐个去掉只读。
    /// </summary>
    public static long DeleteTree(string root)
    {
        long bytes = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                bytes += new FileInfo(file).Length;
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch (IOException)
            {
                // 文件正被占用：交给下面的删除步骤决定成败
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        Directory.Delete(root, recursive: true);
        return bytes;
    }

    private static void Save()
    {
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(BaseDir);
                // 整体替换写：写一半被打断不会留下半截 JSON（里面有令牌）
                AtomicFile.WriteAllText(StorePath, JsonSerializer.Serialize(_sites, GitMirrorJson.Options));
            }
            catch (Exception ex)
            {
                // 保存失败必须让调用方看到（否则表现为"站点没保存/丢失"）
                throw new InvalidOperationException($"站点配置写盘失败：{ex.Message}", ex);
            }
        }
    }
}

/// <summary>上游地址与同步引擎的判定（界面显示与同步运行时共用同一套规则）。</summary>
public static class GitMirrorResolver
{
    /// <summary>解析项目的上游地址：手工覆盖 → GitLab 记录的导入源 → 站点模板推测。</summary>
    public static (string Url, UpstreamSource Source) ResolveUpstream(GitMirrorSite site, GitLabProject project)
    {
        if (site.Overrides.FirstOrDefault(o => o.ProjectId == project.Id && !string.IsNullOrWhiteSpace(o.UpstreamUrl)) is { } ov)
            return (ov.UpstreamUrl.Trim(), UpstreamSource.Override);
        if (!string.IsNullOrWhiteSpace(project.ImportUrl))
            return (project.ImportUrl.Trim(), UpstreamSource.ImportUrl);
        var fromDescription = OriginFromDescription(project.Description);
        if (fromDescription.Length > 0) return (fromDescription, UpstreamSource.Description);
        var templated = ExpandTemplate(site.UpstreamTemplate, project);
        if (templated.Length > 0) return (templated, UpstreamSource.Template);
        return ("", UpstreamSource.None);
    }

    /// <summary>
    /// 项目描述里按 bachp/git-mirror 约定写的 origin（描述是 YAML，取单独一行的 origin: 地址）；
    /// 没写返回空串。这样沿用该约定的项目不用再配一遍上游。
    /// </summary>
    public static string OriginFromDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return "";
        var match = OriginLine.Match(description);
        return match.Success ? match.Groups["url"].Value.Trim().Trim('"', '\'') : "";
    }

    private static readonly Regex OriginLine = new(@"^\s*origin:\s*['""]?(?<url>[^\s""']+)['""]?\s*$", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>展开上游 URL 模板；没配模板返回空串。</summary>
    public static string ExpandTemplate(string? template, GitLabProject project)
    {
        // 模板是给所有缺导入源的项目共用的：不含占位符的"固定地址"会让它们全部指向同一个上游，
        // 把一个仓库的分支推进不相干的项目。只想给某个项目指定上游，应该用该项目的手工覆盖。
        if (string.IsNullOrWhiteSpace(template) || !template.Contains('{')) return "";
        var full = project.PathWithNamespace;
        var slash = full.LastIndexOf('/');
        return template.Trim()
            .Replace("{namespace}", slash < 0 ? "" : full[..slash], StringComparison.OrdinalIgnoreCase)
            .Replace("{project}", project.Path, StringComparison.OrdinalIgnoreCase)
            .Replace("{path}", full, StringComparison.OrdinalIgnoreCase)
            .Replace("{id}", project.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>「自动」引擎：项目已是 GitLab 托管的拉取镜像就走原生，否则本机中转。</summary>
    public static SyncEngine ResolveEngine(SyncEngine configured, GitLabProject project) =>
        configured == SyncEngine.Auto
            ? (project.Mirror ? SyncEngine.Native : SyncEngine.Relay)
            : configured;
}
