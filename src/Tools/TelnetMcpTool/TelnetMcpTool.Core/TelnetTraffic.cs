using System.Text;

namespace TelnetMcpTool.Core;

/// <summary>telnet 收发方向（卡片监控列表与 MCP 日志共用）。</summary>
public enum TelnetDirection
{
    /// <summary>AI（经 MCP）发到远端。</summary>
    AiToHost,

    /// <summary>界面手动发到远端。</summary>
    ManualToHost,

    /// <summary>远端返回的数据。</summary>
    FromHost,

    /// <summary>系统提示（连接/断开、自动登录过程等）。</summary>
    Info,

    /// <summary>AI 调用记录（每次 MCP tools/call 的参数摘要）。</summary>
    AiCall,

    /// <summary>错误提示。</summary>
    Error,
}

/// <summary>一条 telnet 收发/提示记录（Data 为 null 表示纯提示行）。</summary>
public sealed class TelnetTrafficItem
{
    public DateTime Time { get; init; } = DateTime.Now;
    public TelnetDirection Direction { get; init; }

    /// <summary>远端数据的行文本（Info/Error/AiCall 为 null）。</summary>
    public string? Data { get; init; }

    /// <summary>提示文本（仅 Info/Error/AiCall 有效）。</summary>
    public string Message { get; init; } = "";

    public string TimeText => Time.ToString("HH:mm:ss.fff");
}

/// <summary>telnet 内容显示工具：转义、HEX、发送转义还原。</summary>
public static class TelnetText
{
    /// <summary>把一行文本转成 HEX 显示（用于 HEX 模式）。</summary>
    public static string ToHex(string line) =>
        string.Join(" ", Encoding.UTF8.GetBytes(line).Select(b => b.ToString("X2")));

    /// <summary>发送文本按 \r \n \t \xNN 转义还原（"AT\r\n" → 真实回车换行）。</summary>
    public static string Unescape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\' && i + 1 < text.Length)
            {
                switch (text[i + 1])
                {
                    case 'r': sb.Append('\r'); i++; continue;
                    case 'n': sb.Append('\n'); i++; continue;
                    case 't': sb.Append('\t'); i++; continue;
                    case '\\': sb.Append('\\'); i++; continue;
                    case 'x' when i + 3 < text.Length && char.IsAsciiHexDigit(text[i + 2]) && char.IsAsciiHexDigit(text[i + 3]):
                        sb.Append((char)Convert.ToInt32(text.Substring(i + 2, 2), 16));
                        i += 3;
                        continue;
                }
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }
}
