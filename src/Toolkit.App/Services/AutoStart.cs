using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Toolkit.App.Services;

/// <summary>
/// 启动时的命令行参数。目前只有一个：<c>--minimized</c> = 窗口一打开就藏进托盘
/// （「开机自动启动 → 启动后直接藏到托盘」时，写进启动项命令里）。
/// </summary>
internal static class StartOptions
{
    public const string MinimizedArg = "--minimized";

    /// <summary>启动后不显示窗口，直接藏到托盘（主窗口打开时消费一次，之后从托盘恢复不会再触发）。</summary>
    public static bool StartInTray { get; private set; }

    public static void Parse(string[] args) =>
        StartInTray = args.Any(a => a.Equals(MinimizedArg, StringComparison.OrdinalIgnoreCase));

    /// <summary>取出「直接藏到托盘」的标记并清掉。</summary>
    public static bool ConsumeStartInTray()
    {
        var value = StartInTray;
        StartInTray = false;
        return value;
    }
}

/// <summary>
/// 开机自动启动：写当前用户启动项（HKCU\Software\Microsoft\Windows\CurrentVersion\Run）。
/// 普通权限可写、可逆；以注册表里的实际状态为准（用户在任务管理器里删掉了，这里的开关下次启动就是关的）。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>启动项的名字（任务管理器「启动」页里显示的就是它）。</summary>
    public const string ValueName = "SystemToolkit";

    /// <summary>读注册表；读不了当作没开。</summary>
    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string { Length: > 0 };
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>开或关。写不进去就抛出来，让界面看到（不悄悄吞掉）。</summary>
    public static void Set(bool enable, bool startInTray)
    {
        var exe = Environment.ProcessPath
            ?? throw new InvalidOperationException("取不到程序自身的路径，没法写入启动项。");
        using var key = Registry.CurrentUser.CreateSubKey(RunKey)
            ?? throw new InvalidOperationException("打不开当前用户的启动项（注册表 Run 键）。");
        if (enable)
        {
            key.SetValue(ValueName, "\"" + exe + "\"" + (startInTray ? " " + StartOptions.MinimizedArg : ""),
                RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
