using System.Text.RegularExpressions;

namespace GitMirror.Core;

/// <summary>
/// git 地址工具。导入源 URL 里可能内嵌 用户名:令牌——任何显示或记录之前都必须先脱敏。
/// </summary>
public static class UrlTools
{
    /// <summary>URL 内嵌的 userinfo（scheme:// 之后、主机名之前的 user:pass@）。</summary>
    private static readonly Regex UserInfoPattern = new(@"(?<=://)[^/@\s]+@", RegexOptions.Compiled);

    /// <summary>scp 风格地址 git@host:path。</summary>
    private static readonly Regex ScpLikePattern = new(@"^[^@/\s]+@([^:/\s]+)[:/]", RegexOptions.Compiled);

    /// <summary>去掉 HTTP(S) 地址里的 用户名:密码@（显示与记录用；空地址返回空串）。</summary>
    public static string ScrubCredentials(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        var idx = url.IndexOf("://", StringComparison.Ordinal);
        if (idx < 0) return url;
        var rest = url.AsSpan(idx + 3);
        var end = rest.IndexOfAny('/', '?', '#');
        var authority = end < 0 ? rest : rest[..end];
        var at = authority.LastIndexOf('@');
        if (at < 0) return url;
        var tail = end < 0 ? ReadOnlySpan<char>.Empty : rest[end..];
        return string.Concat(url.AsSpan(0, idx + 3), authority[(at + 1)..], tail);
    }

    /// <summary>地址是否内嵌 用户名:密码@。</summary>
    public static bool HasUserInfo(string url)
    {
        var idx = url.IndexOf("://", StringComparison.Ordinal);
        if (idx < 0) return false;
        var end = url.IndexOfAny(new[] { '/', '?', '#' }, idx + 3);
        var authority = end < 0 ? url.AsSpan(idx + 3) : url.AsSpan(idx + 3, end - idx - 3);
        return authority.Contains('@');
    }

    /// <summary>取出地址内嵌的（用户名, 密码）；没有返回 null。</summary>
    public static (string User, string Password)? GetUserInfo(string url)
    {
        var idx = url.IndexOf("://", StringComparison.Ordinal);
        if (idx < 0) return null;
        var end = url.IndexOfAny(new[] { '/', '?', '#' }, idx + 3);
        var authority = end < 0 ? url[(idx + 3)..] : url[(idx + 3)..end];
        var at = authority.LastIndexOf('@');
        if (at < 0) return null;
        var info = authority[..at];
        var colon = info.IndexOf(':');
        var user = Uri.UnescapeDataString(colon < 0 ? info : info[..colon]);
        var password = colon < 0 ? "" : Uri.UnescapeDataString(info[(colon + 1)..]);
        return (user, password);
    }

    /// <summary>把 HTTP(S) 地址的 userinfo 替换成给定用户名与令牌（只供 git 命令行使用，不要显示）。</summary>
    public static string WithCredentials(string url, string user, string secret)
    {
        var clean = ScrubCredentials(url);
        var idx = clean.IndexOf("://", StringComparison.Ordinal);
        if (idx < 0) return clean;
        return $"{clean.AsSpan(0, idx + 3)}{Uri.EscapeDataString(user)}:{Uri.EscapeDataString(secret)}@{clean.AsSpan(idx + 3)}";
    }

    /// <summary>密文脱敏：已知令牌替换成 ***，URL 内嵌 userinfo 一并抹掉。</summary>
    public static string MaskSecrets(string? text, IReadOnlyCollection<string> secrets)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var masked = text;
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret) && masked.Contains(secret))
                masked = masked.Replace(secret, "***", StringComparison.Ordinal);
        }
        return UserInfoPattern.Replace(masked, "***@");
    }

    /// <summary>地址主机（小写）；识别不了返回 null。</summary>
    public static string? HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var idx = url.IndexOf("://", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var end = url.IndexOfAny(new[] { '/', '?', '#' }, idx + 3);
            var authority = (end < 0 ? url[(idx + 3)..] : url[(idx + 3)..end]).Split('@')[^1];
            var host = authority.Contains(':') ? authority[..authority.LastIndexOf(':')] : authority;
            return host.ToLowerInvariant();
        }
        var m = ScpLikePattern.Match(url);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>是否 GitHub 地址（github.com 及其子域）。</summary>
    public static bool IsGitHub(string? url)
    {
        var host = HostOf(url);
        return host is "github.com" || (host?.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase) ?? false);
    }

    public static bool IsHttp(string url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>去掉结尾的 .git。</summary>
    public static string TrimDotGit(string? url) =>
        url is not null && url.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? url[..^4] : url ?? "";

    /// <summary>scp 写法里的仓库路径（git@host:owner/repo 的 owner/repo）。</summary>
    private static readonly Regex ScpPathPattern = new(@"^[^@/\s]+@([^:/\s]+):(.+)$", RegexOptions.Compiled);

    /// <summary>
    /// 把 git 地址换成能在浏览器里打开的网页地址：去掉结尾的 .git；
    /// ssh 写法（git@host:owner/repo、ssh://git@host[:端口]/owner/repo）换成 https://host/owner/repo。
    /// 不是网页地址（本地路径等）返回 null。
    /// </summary>
    public static string? ToWebUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var text = TrimDotGit(url.Trim());
        var scp = ScpPathPattern.Match(text);
        if (scp.Success) return $"https://{scp.Groups[1].Value}/{scp.Groups[2].Value}";
        if (text.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        {
            var rest = text["ssh://".Length..];
            var slash = rest.IndexOf('/');
            var authority = (slash < 0 ? rest : rest[..slash]).Split('@')[^1];
            var host = authority.Contains(':') ? authority[..authority.LastIndexOf(':')] : authority;
            return slash < 0 ? $"https://{host}/" : $"https://{host}/{rest[(slash + 1)..]}";
        }
        return IsHttp(text) ? text : null;
    }

    /// <summary>规范化站点根地址：补 https://、去尾部斜杠；格式不对抛中文异常。</summary>
    public static string NormalizeBaseUrl(string? input)
    {
        var s = (input ?? "").Trim().TrimEnd('/');
        if (s.Length == 0) throw new InvalidOperationException("GitLab 地址不能为空");
        if (!s.Contains("://", StringComparison.Ordinal)) s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("GitLab 地址格式不正确（应形如 https://gitlab.example.com）");
        // SaaS 版只有根路径：带路径的地址一定是把项目页面地址当成了站点地址
        // （实测把 https://gitlab.com/组/项目 填进来，请求会落到登录页并被 Cloudflare 拦成 403，报错完全不指向原因）
        if (uri.AbsolutePath.Trim('/').Length > 0
            && (uri.Host.Equals("gitlab.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("www.gitlab.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("jihulab.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"GitLab 地址「{input?.Trim()}」带着项目路径：这里要填站点根地址 https://{uri.Host}，不要带后面的 /组/项目");
        return uri.AbsoluteUri.TrimEnd('/');
    }

    /// <summary>规范化上游地址（去空白）；为空抛中文异常。</summary>
    public static string NormalizeUpstream(string? input)
    {
        var s = (input ?? "").Trim();
        if (s.Length == 0) throw new InvalidOperationException("上游地址不能为空");
        if (!s.Contains("://", StringComparison.Ordinal) && !ScpLikePattern.IsMatch(s) && !Path.IsPathRooted(s))
            throw new InvalidOperationException("上游地址格式不正确（应为 https://… 或 git@host:path）");
        return s;
    }
}
