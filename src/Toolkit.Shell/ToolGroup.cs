namespace Toolkit.Shell;

/// <summary>
/// 主页上的页签分组：每个分组一个 Tab 页，工具在模块上用 <see cref="ToolModule.Group"/> 声明归属。
/// 顺序即页签顺序；新增一个值，主页就多出一个页签（只显示有卡片的分组）。
/// </summary>
public enum ToolGroup
{
    /// <summary>系统管理（默认）。</summary>
    System,

    /// <summary>开发工具。</summary>
    Dev,

    /// <summary>AI 工具。</summary>
    Ai,

    /// <summary>MCP 服务：给 AI 客户端提供 MCP 能力的工具。</summary>
    Mcp,
}
