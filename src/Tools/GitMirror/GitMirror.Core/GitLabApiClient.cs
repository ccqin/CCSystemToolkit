using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GitMirror.Core;

/// <summary>GitLab API 调用失败（原因已翻译成中文；StatusCode 为 HTTP 状态码，0 = 网络层失败）。</summary>
public sealed class GitLabApiException : Exception
{
    public int StatusCode { get; }

    public GitLabApiException(string message, int statusCode, Exception? inner = null)
        : base(message, inner) => StatusCode = statusCode;
}

/// <summary>GitLab 当前用户。</summary>
public sealed record GitLabUser(string Name, string Username);

/// <summary>精细权限令牌（fine-grained token）的一项授权：作用范围 + 权限名。</summary>
public sealed record GitLabGranularScope(string Access, string[] Permissions);

/// <summary>
/// 访问令牌自身的信息（GET /personal_access_tokens/self）。
/// 经典令牌看 <see cref="Scopes"/>；精细权限令牌（<see cref="Granular"/>）的 scopes 为空，看 <see cref="GranularScopes"/>。
/// </summary>
public sealed record GitLabTokenInfo(string Name, string[] Scopes, DateTime? ExpiresAt, bool Active,
    IReadOnlyList<GitLabGranularScope> GranularScopes, bool Granular = false);

/// <summary>项目的拉取镜像配置（GitLab 17.6+ 的 /mirror/pull 接口）。</summary>
public sealed class PullMirrorInfo
{
    public bool Enabled { get; set; }
    public string Url { get; set; } = "";
    public string UpdateStatus { get; set; } = "";
    public string? LastError { get; set; }
    public DateTime? LastUpdateAt { get; set; }
    public bool OverwritesDiverged { get; set; }

    internal static PullMirrorInfo Parse(JsonElement e)
    {
        static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return new PullMirrorInfo
        {
            Enabled = e.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True,
            Url = Str(e, "url") ?? "",
            UpdateStatus = Str(e, "update_status") ?? "",
            LastError = Str(e, "last_error"),
            LastUpdateAt = GitLabApiClient.ParseTime(Str(e, "last_update_at")),
            OverwritesDiverged = e.TryGetProperty("mirror_overwrites_diverged_branches", out var od) && od.ValueKind == JsonValueKind.True,
        };
    }
}

/// <summary>
/// GitLab REST API（v4）最小客户端：令牌认证、翻页、错误翻译、拉取镜像相关接口。
/// 响应体里的 import_url 等字段可能内嵌凭据——本类不把原始响应体写进任何消息。
/// </summary>
public sealed class GitLabApiClient : IDisposable
{
    private const int PageSize = 100;
    private readonly GitMirrorSite _site;
    private readonly HttpClient _http;
    private readonly string _apiBase;

    /// <summary>出错文本里必须抹掉的密钥。</summary>
    private readonly string[] _secrets;

    public GitLabApiClient(GitMirrorSite site)
    {
        _site = site;
        _apiBase = UrlTools.NormalizeBaseUrl(site.BaseUrl) + "/api/v4";
        _secrets = new[] { site.Token, site.GitHubToken };
        _http = new HttpClient(new HttpClientHandler
        {
            // 内网自建实例常用自签名证书
            ServerCertificateCustomValidationCallback = site.IgnoreTlsErrors
                ? (_, _, _, _) => true
                : null,
        })
        { Timeout = TimeSpan.FromSeconds(30) };
        // .NET 的 HttpClient 默认不带 User-Agent，GitLab 前面的 WAF / 网关常因此直接回 403
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "SystemToolkit-GitMirror/1.0");
        if (!string.IsNullOrWhiteSpace(site.Token))
            _http.DefaultRequestHeaders.Add("PRIVATE-TOKEN", site.Token.Trim());
    }

    /// <summary>校验令牌并返回当前用户。</summary>
    public async Task<GitLabUser> GetCurrentUserAsync(CancellationToken ct)
    {
        string body;
        try
        {
            body = await SendStringAsync(HttpMethod.Get, "/user", null, ct).ConfigureAwait(false);
        }
        catch (GitLabApiException ex) when (ex.StatusCode == 404)
        {
            throw new GitLabApiException(
                $"GitLab 地址下找不到 API（{ex.Message}）：请填写站点根地址（如 https://gitlab.example.com），不要带项目路径", 404);
        }
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
        var username = root.TryGetProperty("username", out var u) ? u.GetString() : null;
        return new GitLabUser(name ?? "", username ?? "");
    }

    /// <summary>
    /// GitLab 版本号（如 17.11.2-ee）；只用于显示。接口不存在，或精细权限令牌没授 Metadata: Read（403）时返回空串——
    /// 精细令牌默认不带这项，它不该拦住连接测试。
    /// </summary>
    public async Task<string> GetVersionAsync(CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await SendStringAsync(HttpMethod.Get, "/version", null, ct).ConfigureAwait(false));
            return doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";
        }
        catch (GitLabApiException ex) when (ex.StatusCode is 404 or 403)
        {
            return "";
        }
    }

    /// <summary>
    /// 令牌自身信息（名称 / 范围 / 到期时间）。查询失败返回 null——令牌没有 api 或 read_api 范围时 GitLab 会拒绝。
    /// 精细权限令牌要 Personal Access Token: Read 才能查，查不到不影响同步。
    /// </summary>
    public async Task<GitLabTokenInfo?> GetTokenInfoAsync(CancellationToken ct)
    {
        try
        {
            var body = await SendStringAsync(HttpMethod.Get, "/personal_access_tokens/self", null, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var scopes = StringArray(root, "scopes");
            var granular = root.TryGetProperty("granular", out var g) && g.ValueKind == JsonValueKind.True;
            var granularScopes = root.TryGetProperty("granular_scopes", out var gs) && gs.ValueKind == JsonValueKind.Array
                ? gs.EnumerateArray()
                    .Where(s => s.ValueKind == JsonValueKind.Object)
                    .Select(s => new GitLabGranularScope(Text(s, "access") ?? "", StringArray(s, "permissions")))
                    .ToList()
                : [];
            return new GitLabTokenInfo(
                Text(root, "name") ?? "",
                scopes,
                ParseTime(Text(root, "expires_at")),
                !root.TryGetProperty("active", out var a) || a.ValueKind == JsonValueKind.True,
                granularScopes,
                granular);
        }
        catch (GitLabApiException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static string[] StringArray(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(x => x.GetString() ?? "").ToArray()
            : [];

    /// <summary>读取单个项目的最新信息。</summary>
    public async Task<GitLabProject> GetProjectAsync(int projectId, CancellationToken ct)
    {
        var body = await SendStringAsync(HttpMethod.Get, $"/projects/{projectId}", null, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        return ParseProject(doc.RootElement);
    }

    /// <summary>
    /// 列出令牌持有人所属的全部未归档项目（含导入源等完整字段；按最后活动倒序）。
    /// 已计划删除的项目会被跳过（它们是只读的，同步必失败），个数记在 <see cref="HiddenPendingDeletion"/>。
    /// onPage：(已取页数, 本页条数)。
    /// </summary>
    public async Task<List<GitLabProject>> ListProjectsAsync(Action<int, int>? onPage, CancellationToken ct)
    {
        var all = new List<GitLabProject>();
        var hidden = 0;
        var page = 1;
        while (true)
        {
            var query = "/projects?membership=true&archived=false&order_by=last_activity_at&sort=desc"
                        + $"&per_page={PageSize}&page={page}";
            using var response = await SendAsync(HttpMethod.Get, query, null, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var pageItems = 0;   // 本页原始条数（含被跳过的）：翻页判断要用它
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                pageItems++;
                var project = ParseProject(item);
                if (!string.IsNullOrWhiteSpace(project.MarkedForDeletionOn))
                {
                    hidden++;
                    continue;
                }
                all.Add(project);
            }
            onPage?.Invoke(page, pageItems);

            // GitLab 用 X-Next-Page 头指示还有下一页（超过 1 万条结果时响应头会被省略，退回按页大小判断）
            var next = response.Headers.TryGetValues("X-Next-Page", out var values) ? values.FirstOrDefault() : null;
            if (string.IsNullOrEmpty(next) ? pageItems < PageSize : !int.TryParse(next, out page)) break;
        }
        HiddenPendingDeletion = hidden;
        return all;
    }

    /// <summary>最近一次 <see cref="ListProjectsAsync"/> 跳过了多少个已计划删除的项目。</summary>
    public int HiddenPendingDeletion { get; private set; }

    /// <summary>读取拉取镜像配置；接口不存在（GitLab &lt; 17.6）时返回 null。</summary>
    public async Task<PullMirrorInfo?> GetPullMirrorAsync(int projectId, CancellationToken ct)
    {
        try
        {
            var body = await SendStringAsync(HttpMethod.Get, $"/projects/{projectId}/mirror/pull", null, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            return PullMirrorInfo.Parse(doc.RootElement);
        }
        catch (GitLabApiException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
    }

    /// <summary>写入拉取镜像配置并启用（GitLab 17.6+）。url 须为不含凭据的地址，凭据走 auth_user / auth_password。</summary>
    public async Task<PullMirrorInfo> SetPullMirrorAsync(int projectId, string url, string? authUser, string? authPassword,
        bool overwriteDiverged, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["url"] = url,
            ["enabled"] = true,
            ["mirror_overwrites_diverged_branches"] = overwriteDiverged,
        };
        if (authUser is not null && authPassword is not null)
        {
            payload["auth_user"] = authUser;
            payload["auth_password"] = authPassword;
        }
        var body = await SendStringAsync(HttpMethod.Put, $"/projects/{projectId}/mirror/pull", JsonContent(payload), ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        return PullMirrorInfo.Parse(doc.RootElement);
    }

    /// <summary>触发一次「立即更新」；接口不存在时返回 false（只能等 GitLab 的定时镜像）。</summary>
    public async Task<bool> TriggerPullAsync(int projectId, CancellationToken ct)
    {
        try
        {
            await SendStringAsync(HttpMethod.Post, $"/projects/{projectId}/mirror/pull", null, ct).ConfigureAwait(false);
            return true;
        }
        catch (GitLabApiException ex) when (ex.StatusCode == 404)
        {
            return false;
        }
    }

    /// <summary>
    /// 旧版（GitLab &lt; 17.6，没有独立的镜像接口）配置拉取镜像：改项目的 import_url 并打开 mirror。
    /// 返回 GitLab 回报的 mirror 开关——免费版会把 mirror 参数按许可过滤掉，此时返回 false。
    /// </summary>
    public async Task<bool> LegacyEnableMirrorAsync(int projectId, string urlWithCredentials, bool overwriteDiverged, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["import_url"] = urlWithCredentials,
            ["mirror"] = true,
            ["mirror_overwrites_diverged_branches"] = overwriteDiverged,
        };
        var body = await SendStringAsync(HttpMethod.Put, $"/projects/{projectId}", JsonContent(payload), ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        return ParseProject(doc.RootElement).Mirror;
    }

    // ===== 内部 =====

    private async Task<string> SendStringAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        using var response = await SendAsync(method, path, content, ct).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, _apiBase + path);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (content is not null) req.Content = content;

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            var host = UrlTools.HostOf(_site.BaseUrl) ?? _site.BaseUrl;
            var message = ex.InnerException is AuthenticationException
                ? "TLS 证书校验失败：自签名/内网证书请在站点设置里勾选「忽略 TLS 证书错误」"
                : $"无法连接 GitLab（{host}）：{ex.Message}";
            throw new GitLabApiException(message, 0, ex);
        }

        var what = $"{method.Method} {path}";
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !mediaType.EndsWith("json", StringComparison.OrdinalIgnoreCase))
        {
            // GitLab 接口的响应一律是 JSON：不是 JSON 就说明响应不是 GitLab 应用给的
            var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (response.IsSuccessStatusCode && raw.Trim().Length == 0)
                return response;   // 例如触发镜像的 200 没有响应体
            var succeeded = response.IsSuccessStatusCode;
            var finalUri = response.RequestMessage?.RequestUri?.ToString() ?? "";
            var server = string.Join(" ", response.Headers.Server.Select(p => p.ToString()));
            response.Dispose();
            if (succeeded)
                throw new GitLabApiException(DescribeNonJson(mediaType, finalUri, raw, what) + AddressNote(finalUri), 0);
            throw new GitLabApiException(DescribeBlocked(code, server, mediaType, raw, what) + AddressNote(finalUri), code);
        }

        if (response.IsSuccessStatusCode) return response;

        var finalAddress = response.RequestMessage?.RequestUri?.ToString() ?? "";
        var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        response.Dispose();
        var detail = UrlTools.MaskSecrets(ExtractMessage(errorBody), _secrets);
        var reason = status switch
        {
            401 => "令牌无效、已过期或已被吊销：请确认填的是 GitLab 的个人 / 项目 / 群组访问令牌，不是 GitHub 令牌、部署令牌或登录密码",
            403 => ForbiddenReason(detail),
            404 => "接口不存在或无权访问该项目",
            _ => $"GitLab 返回 HTTP {status}",
        };
        throw new GitLabApiException(
            $"{reason}（HTTP {status}，{what}）" + (detail.Length > 0 ? $"。GitLab 返回：{detail}" : "") + AddressNote(finalAddress),
            status);
    }

    /// <summary>
    /// 填的 GitLab 地址带着路径、或请求落到了登录页时，提醒这多半是把项目页面地址当成了站点地址
    /// （没有这种情况返回空串）。
    /// </summary>
    private string AddressNote(string finalUri)
    {
        string typed;
        try
        {
            typed = UrlTools.NormalizeBaseUrl(_site.BaseUrl);
        }
        catch (InvalidOperationException)
        {
            return "";   // 地址本身不合法：别在报错路径上再抛，盖住真正的原因
        }
        var hasPath = new Uri(typed).AbsolutePath.Trim('/').Length > 0;
        if (finalUri.Contains("/users/sign_in", StringComparison.OrdinalIgnoreCase))
        {
            return hasPath
                ? $"。请求最终落在了 GitLab 的登录页而不是接口上：GitLab 地址「{_site.BaseUrl.Trim()}」带着路径，多半是把项目页面地址填成了站点地址——请改填站点根地址（如 https://gitlab.com）"
                : "。请求最终落在了 GitLab 的登录页而不是接口上：GitLab 地址多半填错了（应填站点根地址）";
        }
        return hasPath
            ? $"。注意：GitLab 地址「{_site.BaseUrl.Trim()}」带着路径——如果粘贴的是项目页面地址，请改填站点根地址（如 https://gitlab.com）"
            : "";
    }

    /// <summary>403 且响应体是 GitLab 的 JSON：按 GitLab 给的原因细分。</summary>
    private static string ForbiddenReason(string detail)
    {
        if (detail.Contains("insufficient_granular_scope", StringComparison.OrdinalIgnoreCase))
            // 必需的排前面、只影响显示的排最后：曾把 User: Read 写在第一位，用户照着补了权限还是被提示，以为令牌不行
            return "精细权限令牌（fine-grained token）没有授予这项操作。"
                   + "最省事：到 GitLab 的 Access → Personal access tokens，在 Generate token 下拉里选 Legacy token 并勾选 api 范围，换一个令牌。"
                   + "想继续用精细令牌，就重新生成一个并授予：Project: Read（检索项目，必需）、Code: Push（推送代码，必需；推送方式选 SSH 时不需要），"
                   + "建议再加 Code: Download（git 读取仓库现状，缺了改用试推比对）；"
                   + "User: Read / Metadata: Read / Personal Access Token: Read 只影响界面显示，可不给";
        if (detail.Contains("insufficient_scope", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("higher privileges", StringComparison.OrdinalIgnoreCase))
            return "令牌范围不足：访问令牌要勾选 api 范围（只有 read_user / read_api 的令牌做不了同步所需的写操作）";
        if (detail.Contains("not allowed to use this token", StringComparison.OrdinalIgnoreCase))
            return "令牌限制了来源 IP：这个访问令牌设了 IP 白名单，本机出口 IP 不在其中";
        if (detail.Contains("Retry later", StringComparison.OrdinalIgnoreCase))
            return "GitLab 暂时封禁了本机 IP（短时间内登录 / 认证失败次数过多）：过一会儿再试";
        return "GitLab 拒绝访问：令牌能通过认证，但这个账号或令牌被禁止调用接口。常见原因："
               + "① 令牌范围不够（需要 api）② 账号所在群组启用了 SAML SSO 强制，要先在浏览器登录一次 GitLab "
               + "③ 令牌设了 IP 白名单 ④ 账号被停用或受限";
    }

    /// <summary>2xx 但不是 JSON：多半被统一认证 / 网关重定向到了别的页面。</summary>
    private string DescribeNonJson(string? mediaType, string finalUri, string raw, string what) =>
        !finalUri.Contains("/api/v4/", StringComparison.Ordinal)
            ? $"请求被重定向到了别的页面（{what} → {finalUri}）：GitLab 前面有统一认证网关，接口路径没有放行"
              + "——请让管理员对 /api/ 路径免登录，或改用不经网关的直连地址" + Snippet(raw)
            : $"接口返回的不是 JSON（{what}，类型 {mediaType ?? "未注明"}）：GitLab 地址可能填错了"
              + "（应填站点根地址，如 https://gitlab.example.com），或被前置网关改写" + Snippet(raw);

    /// <summary>非 2xx 且不是 JSON：响应不是 GitLab 应用给的。</summary>
    private string DescribeBlocked(int status, string server, string? mediaType, string raw, string what)
    {
        if (raw.Contains("Retry later", StringComparison.OrdinalIgnoreCase))
            return $"GitLab 暂时限流或封禁了本机 IP（HTTP {status}，{what}）：短时间内登录 / 认证失败次数过多，过一会儿再试";
        if (status == 429)
            return $"请求过于频繁（HTTP 429，{what}）：稍后再试";
        var via = (mediaType is null ? "" : $"类型 {mediaType}，") + (server.Length > 0 ? $"Server: {server}，" : "");
        return $"HTTP {status}（{what}）：这个响应不是 GitLab 接口返回的 JSON（{via}见响应开头）"
               + "——多半来自 GitLab 前面的反向代理 / WAF / 统一认证，或本机代理软件的拦截，而不是令牌权限问题" + Snippet(raw);
    }

    /// <summary>错误响应的开头片段（空白折叠、密钥脱敏），没有内容返回空串。</summary>
    private string Snippet(string raw)
    {
        var text = string.Join(' ', UrlTools.MaskSecrets(raw, _secrets).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? "" : "。响应开头：" + (text.Length > 160 ? text[..160] + "…" : text);
    }

    /// <summary>
    /// 取出 GitLab 错误响应里的原因：message / error（字符串或数组）；
    /// OAuth2 风格的错误把真正的原因放在 error_description 里（精细权限令牌权限不足时会写明缺的是哪一项权限），一并带上。
    /// </summary>
    private static string ExtractMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "";
            if (!root.TryGetProperty("message", out var m) && !root.TryGetProperty("error", out m)) return "";
            string error;
            if (m.ValueKind == JsonValueKind.String) error = m.GetString() ?? "";
            else if (m.ValueKind == JsonValueKind.Array) error = string.Join("；", m.EnumerateArray().Select(x => x.ToString()));
            else error = m.ToString();
            var description = Text(root, "error_description");
            return description is { Length: > 0 } ? $"{error}: {description}" : error;
        }
        catch (JsonException)
        {
            return "";
        }
    }

    internal static GitLabProject ParseProject(JsonElement e)
    {
        static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static bool Bool(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        var access = 0;
        if (e.TryGetProperty("permissions", out var perm) && perm.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "project_access", "group_access" })
            {
                if (perm.TryGetProperty(key, out var link) && link.ValueKind == JsonValueKind.Object
                    && link.TryGetProperty("access_level", out var lv) && lv.TryGetInt32(out var level))
                    access = Math.Max(access, level);
            }
            // 项目创建者不在成员表里时只回报 project_creator
            if (access == 0 && Bool(perm, "project_creator")) access = 50;
        }

        return new GitLabProject
        {
            Id = e.TryGetProperty("id", out var id) && id.TryGetInt32(out var n) ? n : 0,
            Name = Str(e, "name") ?? "",
            Path = Str(e, "path") ?? "",
            PathWithNamespace = Str(e, "path_with_namespace") ?? "",
            WebUrl = Str(e, "web_url") ?? "",
            HttpUrlToRepo = Str(e, "http_url_to_repo") ?? "",
            SshUrlToRepo = Str(e, "ssh_url_to_repo") ?? "",
            Description = Str(e, "description") ?? "",
            DefaultBranch = Str(e, "default_branch") ?? "",
            ImportUrl = Str(e, "import_url"),
            ImportType = Str(e, "import_type"),
            ImportStatus = Str(e, "import_status") ?? "",
            ImportError = Str(e, "import_error"),
            MarkedForDeletionOn = Str(e, "marked_for_deletion_on"),
            Mirror = Bool(e, "mirror"),
            MirrorOverwritesDivergedBranches = Bool(e, "mirror_overwrites_diverged_branches"),
            EmptyRepo = Bool(e, "empty_repo"),
            AccessLevel = access,
            LastActivityAt = ParseTime(Str(e, "last_activity_at")),
        };
    }

    internal static DateTime? ParseTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return null;
        return DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d.LocalDateTime : null;
    }

    private static HttpContent JsonContent(JsonObject payload) =>
        new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

    public void Dispose() => _http.Dispose();
}
