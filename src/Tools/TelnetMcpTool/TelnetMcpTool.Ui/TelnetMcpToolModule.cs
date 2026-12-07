using Avalonia.Controls;
using TelnetMcpTool.Core;
using TelnetMcpTool.Ui.ViewModels;
using TelnetMcpTool.Ui.Views;
using Toolkit.Shell;
using Toolkit.Shell.Mcp;

namespace TelnetMcpTool.Ui;

/// <summary>telnet MCP 工具模块：连接 telnet 主机交互命令（含 MCP 服务，AI 可直接调用）。</summary>
public sealed class TelnetMcpToolModule : ToolModule
{
    /// <summary>工具显示名（统一日志来源标记）。</summary>
    public const string ToolTitle = "Telnet MCP";

    static TelnetMcpToolModule() => McpServiceRegistry.Register(TelnetMcpRuntime.Instance);

    public override string Id => "telnetmcp";
    public override string Title => ToolTitle;
    public override string Glyph => "🖥️";
    public override ToolGroup Group => ToolGroup.Mcp;

    public override string Description =>
        "连接 telnet 主机执行命令（TCP + IAC 协商过滤，支持 UTF-8/GBK 与自动登录），内置 telnet MCP 能力：AI 经 MCP 协议连接、发命令、等提示符，卡片实时监控交互内容。";

    public override UserControl CreateView() => new TelnetMcpView { DataContext = new TelnetMcpViewModel(Host) };
}
