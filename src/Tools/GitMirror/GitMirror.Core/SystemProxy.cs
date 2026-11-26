using System.Net;
using Microsoft.Win32;

namespace GitMirror.Core;

/// <summary>
/// 访问 GitHub 要不要走代理的判定。git 命令本身不读 Windows 的系统代理设置
/// （Clash 等的「系统代理」开关只影响浏览器和 .NET 程序），所以这里替它决定。
/// </summary>
public static class SystemProxy
{
    private const string InternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    /// <summary>
    /// 按站点设置解析 GitHub 用的代理地址：direct → null（直连）；填了地址 → 原样；
    /// 留空 → 当前 Windows 系统代理（没有则 null）。
    /// </summary>
    public static string? ResolveGitHubProxy(GitMirrorSite site)
    {
        var configured = (site.GitHubProxy ?? "").Trim();
        if (configured.Length == 0) return WindowsSystemProxy();
        return configured.Equals("direct", StringComparison.OrdinalIgnoreCase) ? null : configured;
    }

    /// <summary>
    /// 当前 Windows 系统代理（每次现读注册表：用户会在程序运行期间开关代理）。
    /// 开着且是固定地址就用它；用了 PAC 脚本或读不到时退回 .NET 的默认代理；没有代理返回 null。
    /// </summary>
    public static string? WindowsSystemProxy()
    {
        try
        {
            if (OperatingSystem.IsWindows() && ReadWindowsProxy(out var proxy)) return proxy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 读不到注册表：交给 .NET 的默认代理判断
        }
        try
        {
            return HttpClient.DefaultProxy.GetProxy(new Uri("https://github.com/"))?.ToString();
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool ReadWindowsProxy(out string proxy)
    {
        proxy = "";
        using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey);
        var enabled = key?.GetValue("ProxyEnable") is int flag && flag != 0;
        return enabled && TryNormalizeProxyServer(key?.GetValue("ProxyServer") as string, out proxy);
    }

    /// <summary>系统代理地址可能是 "host:port"、"http=a:1;https=b:2" 或 "socks=host:port"，统一成带协议的地址。</summary>
    public static bool TryNormalizeProxyServer(string? server, out string proxy)
    {
        proxy = "";
        if (string.IsNullOrWhiteSpace(server)) return false;
        string Pick(string name)
        {
            foreach (var part in server.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var eq = part.IndexOf('=');
                if (eq < 0)
                {
                    if (!server.Contains('=')) return part;   // 整体就是 host:port
                    continue;
                }
                if (part[..eq].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return part[(eq + 1)..].Trim();
            }
            return "";
        }
        var address = Pick("https");
        if (address.Length == 0) address = Pick("http");
        if (address.Length == 0)
        {
            var socks = Pick("socks");
            if (socks.Length == 0) return false;
            proxy = socks.Contains("://", StringComparison.Ordinal) ? socks : "socks5://" + socks;
            return true;
        }
        if (address.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || address.StartsWith("socks", StringComparison.OrdinalIgnoreCase))
            proxy = address;
        else
            proxy = "http://" + address;
        return true;
    }
}
