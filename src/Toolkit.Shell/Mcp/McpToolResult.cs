using System.Text.Json.Nodes;

namespace Toolkit.Shell.Mcp;

/// <summary>日志只接收 Text，二进制内容只在组装 MCP 响应时编码。</summary>
public sealed record McpToolResult(string Text, byte[]? Png = null)
{
    internal JsonArray Content()
    {
        var blocks = new JsonArray();
        if (Text.Length > 0 || Png == null) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = Text });
        if (Png != null) blocks.Add(new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = Convert.ToBase64String(Png) });
        return blocks;
    }
}
