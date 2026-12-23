using AdbMcpTool.Core;
using Avalonia.Controls;
using Toolkit.Shell;
using Toolkit.Shell.Mcp;

namespace AdbMcpTool.Ui;

public sealed class AdbMcpToolModule : ToolModule
{
    public const string ToolTitle = "ADB 手机控制";
    static AdbMcpToolModule() => McpServiceRegistry.Register(AdbMcpRuntime.Instance);
    public override string Id => "adbmcp";
    public override string Title => ToolTitle;
    public override string Glyph => "📱";
    public override ToolGroup Group => ToolGroup.Mcp;
    public override string Description => "查看 Android 屏幕，用鼠标点击、滑动或保存截图。授权后可让 AI 操作当前设备并查看操作记录。";
    public override UserControl CreateView() => new AdbMcpView { DataContext = new AdbViewModel(Host) };
}
