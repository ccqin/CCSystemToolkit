using Avalonia.Controls;
using EjectHelper.Ui.ViewModels;
using EjectHelper.Ui.Views;
using Toolkit.Shell;
using Toolkit.Shell.Mcp;

namespace EjectHelper.Ui;

/// <summary>安全弹出工具模块：列出可弹出的设备（与任务栏"安全删除硬件"同一机制弹出），查占用走系统句柄表，支持优雅关闭 / 结束进程 / 强制关闭句柄。</summary>
public sealed class EjectHelperToolModule : ToolModule
{
    /// <summary>工具显示名（统一日志来源标记）。</summary>
    public const string ToolTitle = "安全弹出";

    static EjectHelperToolModule() { }

    public override string Id => "ejecthelper";
    public override string Title => ToolTitle;
    public override string Glyph => "💾";

    public override string Description =>
        "U 盘 / 移动硬盘提示\"设备正在使用中\"？一键安全弹出（与任务栏同一机制，普通权限即可）；被拒时直接查出是哪些进程打开着哪些文件 / 目录，优雅关闭、结束进程或强制关闭句柄后再弹。插拔自动刷新。";

    public override UserControl CreateView() => new EjectHelperView { DataContext = new EjectHelperViewModel(Host) };
}
