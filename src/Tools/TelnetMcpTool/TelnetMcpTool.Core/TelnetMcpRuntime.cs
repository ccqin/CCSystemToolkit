using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toolkit.Shell.Mcp;

namespace TelnetMcpTool.Core;

/// <summary>
/// telnet MCP 运行时（进程级单例）：持有 telnet 客户端与收发监控，实现 <see cref="IMcpServiceDefinition"/>
/// 作为「telnet 能力」注册进 McpServiceRegistry——由聚合网关统一对外。监控记录落 telnet_records 表，重启读回。
/// </summary>
public sealed class TelnetMcpRuntime : IMcpServiceDefinition
{
    private const int MaxItems = 1000;
    private readonly object _lock = new();
    private readonly List<TelnetTrafficItem> _items = [];
    private bool _historyLoaded;
    private bool _enabled = true;
    private long _calls;

    private TelnetMcpRuntime()
    {
        TelnetClientService.EnsureGbkSupport();   // GBK 设备支持（CodePages）
        Client.LineReceived += line =>
            Record(new TelnetTrafficItem { Direction = TelnetDirection.FromHost, Data = line });
        Client.ConnectionChanged += connected =>
        {
            if (!connected)
                Record(new TelnetTrafficItem { Direction = TelnetDirection.Info, Message = "连接已断开" });
        };
    }

    public static TelnetMcpRuntime Instance { get; } = new();

    /// <summary>telnet 客户端（UI 与 MCP 工具共用）。</summary>
    public TelnetClientService Client { get; } = new();

    /// <summary>每次收发/提示触发一条（读线程上，订阅方自行调度 UI）。</summary>
    public event Action<TelnetTrafficItem>? Traffic;

    public TelnetTrafficItem[] Snapshot()
    {
        EnsureHistory();
        lock (_lock) return [.. _items];
    }

    public void ClearHistory()
    {
        EnsureHistory();
        lock (_lock) _items.Clear();
        TelnetRecordStore.Clear();
    }

    private void EnsureHistory()
    {
        if (_historyLoaded) return;
        _historyLoaded = true;
        foreach (var item in TelnetRecordStore.LoadRecent(MaxItems))
        {
            lock (_lock) _items.Add(item);
        }
    }

    private void Record(TelnetTrafficItem item)
    {
        EnsureHistory();
        lock (_items)
        {
            _items.Add(item);
            while (_items.Count > MaxItems) _items.RemoveAt(0);
        }
        TelnetRecordStore.Append(item);
        Traffic?.Invoke(item);
    }

    public void RaiseInfo(string message) =>
        Record(new TelnetTrafficItem { Direction = TelnetDirection.Info, Message = message });

    public void RaiseError(string message) =>
        Record(new TelnetTrafficItem { Direction = TelnetDirection.Error, Message = message });

    private void RaiseAiCall(string message) =>
        Record(new TelnetTrafficItem { Direction = TelnetDirection.AiCall, Message = message });

    // ===== IMcpServiceDefinition（能力） =====

    public string Id => "telnet";
    public string Name => "telnet MCP";
    public string Description => "AI 客户端经 MCP 协议连接 telnet 主机、交互命令（经聚合网关对外；支持自动登录与提示符等待）";

    public bool Enabled => _enabled;

    public long TotalCalls => _calls;

    public event Action? StateChanged;

    public void SetEnabled(bool enabled)
    {
        if (_enabled == enabled) return;
        _enabled = enabled;
        RaiseInfo(enabled ? "telnet 能力已启用（工具进入网关清单）" : "telnet 能力已停用（工具从网关清单移除）");
        StateChanged?.Invoke();
    }

    public JsonArray BuildTools() =>
    [
        new JsonObject
        {
            ["name"] = "telnet_connect",
            ["description"] = "连接 telnet 主机。给了 username/password 会自动等登录提示并登录（login:/password: 大小写不敏感）；"
                + "encoding 支持 utf-8/gbk（中文设备常为 gbk）。返回连接/登录过程中收到的文本。",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["host"] = new JsonObject { ["type"] = "string", ["description"] = "主机地址（IP 或域名）" },
                    ["port"] = new JsonObject { ["type"] = "integer", ["default"] = 23, ["description"] = "端口（默认 23）" },
                    ["username"] = new JsonObject { ["type"] = "string", ["description"] = "登录用户名（可选，给了就自动登录）" },
                    ["password"] = new JsonObject { ["type"] = "string", ["description"] = "登录密码（可选）" },
                    ["encoding"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = new JsonArray("utf-8", "gbk"), ["default"] = "utf-8",
                        ["description"] = "文本编码（中文设备常为 gbk）",
                    },
                    ["login_timeout_ms"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = 10000,
                        ["description"] = "等登录提示 / 登录完成的毫秒数",
                    },
                    ["line_history"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = 0,
                        ["description"] = "行历史保留条数：0=全部缓存（默认）；大于 0 只保留最近 N 行",
                    },
                },
                ["required"] = new JsonArray("host"),
            },
        },
        new JsonObject
        {
            ["name"] = "telnet_disconnect",
            ["description"] = "断开当前 telnet 连接。",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject(),
            },
        },
        new JsonObject
        {
            ["name"] = "telnet_send",
            ["description"] = "发送命令并等待输出。两种等法：给 wait_pattern 就等到该文本出现（推荐——用提示符，如 # 或 root@，"
                + "timeout_ms 默认 30000，长命令一次拿全输出，不用轮询）；否则按 wait_ms 固定毫秒（默认 600，0=只发不等）。"
                + "newline=true（默认）自动补 \\r\\n。命令超长（>256 字符，多数嵌入式 shell 输入行上限）会明确提示；回显缺失也会提示（可能被设备截断）。",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["data"] = new JsonObject { ["type"] = "string", ["description"] = "要发送的命令文本（如 \"ls -l\"）" },
                    ["newline"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "末尾自动附加 \\r\\n（交互式命令需要）",
                    },
                    ["wait_ms"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = 600,
                        ["description"] = "固定等待毫秒数（wait_pattern 未给时用；0=只发不等）",
                    },
                    ["wait_pattern"] = new JsonObject
                    {
                        ["type"] = "string", ["default"] = "",
                        ["description"] = "等到该文本出现才返回（推荐用提示符，如 # 或 root@）——长命令一次拿全输出",
                    },
                    ["timeout_ms"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = 30000,
                        ["description"] = "wait_pattern 模式的超时毫秒数",
                    },
                },
                ["required"] = new JsonArray("data"),
            },
        },
        new JsonObject
        {
            ["name"] = "telnet_read_until",
            ["description"] = "持续读取直到出现指定文本（提示符交互的核心，如 pattern=\"root@.*#\" 的固定部分或命令名）。"
                + "返回匹配出现前收到的全部文本；超时返回已收到的文本并说明未匹配。",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["pattern"] = new JsonObject { ["type"] = "string", ["description"] = "要等待的文本（如提示符 \"#\"、\"更多\"、命令回显）" },
                    ["timeout_ms"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = 15000,
                        ["description"] = "最长等待毫秒数",
                    },
                    ["case_sensitive"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = false,
                        ["description"] = "大小写敏感（默认不敏感）",
                    },
                },
                ["required"] = new JsonArray("pattern"),
            },
        },
        new JsonObject
        {
            ["name"] = "telnet_read",
            ["description"] = "读取 telnet 返回的数据：timeout_ms=0 读未读缓冲；大于 0 最多等新数据毫秒数；"
                + "lines 大于 0 返回最近 N 行（带行号）；from_line/to_line 按行号范围返回。",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["timeout_ms"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = 0,
                        ["description"] = "实时读：等待新数据的毫秒数（0=立即返回缓冲）",
                    },
                    ["lines"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = 0,
                        ["description"] = "返回最近 N 条接收行（带行号）",
                    },
                    ["from_line"] = new JsonObject { ["type"] = "integer", ["default"] = 0, ["description"] = "按行号读取起点" },
                    ["to_line"] = new JsonObject { ["type"] = "integer", ["default"] = 0, ["description"] = "按行号读取终点" },
                },
            },
        },
        new JsonObject
        {
            ["name"] = "telnet_status",
            ["description"] = "查询当前连接状态（主机/编码/行号统计/累计收发）。",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject(),
            },
        },
    ];

    public string ExecuteTool(string name, JsonElement args)
    {
        var result = name switch
        {
            "telnet_connect" => Connect(args),
            "telnet_disconnect" => Disconnect(),
            "telnet_send" => Send(args),
            "telnet_read_until" => ReadUntil(args),
            "telnet_read" => Read(args),
            "telnet_status" => Status(),
            _ => throw new InvalidOperationException($"未知工具：{name}"),
        };
        _calls++;
        return result;
    }

    public void OnToolCalled(string name, JsonElement args, string result, bool isError)
    {
        var brief = result.Length > 120 ? result[..120] + "…" : result;
        RaiseAiCall(isError
            ? $"AI 调用 {name}{SummarizeArgs(args)} 失败：{brief}"
            : $"AI 调用 {name}{SummarizeArgs(args)}");
    }

    private static string SummarizeArgs(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object) return "()";
        var json = args.GetRawText();
        if (args.TryGetProperty("password", out _))
        {
            var obj = JsonObject.Parse(json)!.AsObject();
            obj["password"] = "***";   // 密码不进监控日志
            json = obj.ToJsonString();
        }
        return json.Length > 160 ? $"({json[..160]}…)" : $"({json})";
    }

    // ===== 工具实现 =====

    private string Connect(JsonElement args)
    {
        var host = McpHttpServer.ArgString(args, "host")
            ?? throw new InvalidOperationException("缺少参数 host");
        var port = McpHttpServer.ArgInt(args, "port", 23);
        var username = McpHttpServer.ArgString(args, "username");
        var password = McpHttpServer.ArgString(args, "password");
        var encoding = McpHttpServer.ArgString(args, "encoding") ?? "utf-8";
        var loginTimeout = McpHttpServer.ArgInt(args, "login_timeout_ms", 10000);
        var lineHistory = Math.Max(0, McpHttpServer.ArgInt(args, "line_history", 0));

        RaiseInfo($"正在连接 {host}:{port}（{encoding.ToUpperInvariant()}）…");
        Client.ConnectAsync(host, port, encoding, lineHistory, Math.Min(loginTimeout, 15000)).GetAwaiter().GetResult();
        RaiseInfo($"已连接 {host}:{port}（编码 {Client.EncodingName}）");

        var sb = new StringBuilder();
        sb.AppendLine($"✅ 已连接 {host}:{port}（编码 {Client.EncodingName}）。");

        if (!string.IsNullOrEmpty(username))
        {
            // 经典等待字串：ogin 覆盖 login/Login，assword 覆盖 password/Password
            var (loginText, loginHit) = Client.WaitUntil("ogin", loginTimeout, caseSensitive: false);
            if (loginHit)
            {
                Client.Send(username + "\r\n", TelnetDirection.AiToHost);
                RaiseInfo($"自动登录：已发送用户名 {username}");
                var (pwText, pwHit) = string.IsNullOrEmpty(password)
                    ? ("", false)
                    : Client.WaitUntil("assword", Math.Min(loginTimeout, 8000), caseSensitive: false);
                if (pwHit)
                {
                    Client.Send(password + "\r\n", TelnetDirection.AiToHost);
                    RaiseInfo("自动登录：已发送密码（内容不记录）");
                }
                // 登录完成：再等一段输出（提示符或 MOTD）
                var rest = Client.WaitUntil("\u0001", 1200, caseSensitive: true).Text;
                sb.AppendLine("自动登录完成，登录过程输出：");
                sb.AppendLine(TrimDump(loginText + pwText + rest));
            }
            else
            {
                sb.AppendLine("（未检测到登录提示，主机可能无需登录；连接后收到的内容：）");
                sb.AppendLine(TrimDump(loginText));
            }
        }
        else
        {
            var hello = Client.WaitUntil("\u0001", 800, caseSensitive: true).Text;
            if (hello.Length > 0)
            {
                sb.AppendLine("连接后收到的内容：");
                sb.AppendLine(TrimDump(hello));
            }
        }
        sb.Append("现在可用 telnet_send 发送命令、telnet_read_until 等提示符。");
        return sb.ToString();
    }

    private static string TrimDump(string text)
    {
        text = text.Replace("\r\n", "\n").TrimEnd('\n');
        return text.Length > 1500 ? text[..1500] + "…" : text;
    }

    private string Disconnect()
    {
        if (!Client.IsConnected)
        {
            Client.Disconnect();
            return "未连接，无需断开。";
        }
        var where = $"{Client.Host}:{Client.Port}";
        Client.Disconnect();
        return $"已断开 {where}。";
    }

    /// <summary>多数嵌入式 shell 输入行上限（超出大概率被设备静默截断）。</summary>
    private const int LongCommandChars = 256;

    private string Send(JsonElement args)
    {
        var data = McpHttpServer.ArgString(args, "data")
            ?? throw new InvalidOperationException("缺少参数 data");
        var newline = McpHttpServer.ArgBool(args, "newline", true);
        var wait = McpHttpServer.ArgInt(args, "wait_ms", 600);
        var pattern = McpHttpServer.ArgString(args, "wait_pattern") ?? "";
        var patternTimeout = McpHttpServer.ArgInt(args, "timeout_ms", 30000);

        var text = TelnetText.Unescape(data);
        var command = text.TrimEnd('\r', '\n');
        if (newline && !text.EndsWith('\r') && !text.EndsWith('\n'))
            text += "\r\n";
        Client.Send(text, TelnetDirection.AiToHost);

        // 超长提示：多数 tshell 输入行上限 256，超出大概率被静默截断
        var warnings = new List<string>();
        if (command.Length > LongCommandChars)
            warnings.Add($"⚠ 命令 {command.Length} 字符超过常见 shell 输入行上限（{LongCommandChars}），大概率被设备截断——建议分段发送，或把内容做成文件用文件传输上传");

        string resp;
        bool matched = true;
        if (pattern.Length > 0)
        {
            (resp, matched) = Client.WaitUntil(pattern, patternTimeout, caseSensitive: false);
        }
        else if (wait <= 0)
        {
            resp = "";
        }
        else
        {
            resp = Client.WaitUntil("\u0001", wait, caseSensitive: true).Text;
        }

        // 回显比对（仅超长命令做：回显里找不到命令开头 → 大概率真被截断；普通命令不比，很多终端本就不回显）
        if (command.Length > LongCommandChars && resp.Length > 0)
        {
            var echoProbe = command.Length > 64 ? command[..64] : command;
            if (resp.IndexOf(echoProbe, StringComparison.Ordinal) < 0)
                warnings.Add("⚠ 未在回显中找到命令开头（设备可能截断了输入行，或该终端不回显）");
        }

        var head = pattern.Length > 0
            ? (matched ? $"已发送 {text.Length} 字符，已等到「{pattern}」" : $"已发送 {text.Length} 字符；等待 {patternTimeout}ms 未出现「{pattern}」")
            : (wait <= 0 ? $"已发送 {text.Length} 字符。" : (resp.Length == 0 ? $"已发送 {text.Length} 字符；等待 {wait}ms 未收到输出。" : $"已发送 {text.Length} 字符"));
        var sb = new StringBuilder(head);
        foreach (var w in warnings) sb.Append('\n').Append(w);
        if (resp.Length > 0) sb.Append('\n').Append("输出：\n").Append(TrimDump(resp));
        return sb.ToString();
    }

    private string ReadUntil(JsonElement args)
    {
        var pattern = McpHttpServer.ArgString(args, "pattern")
            ?? throw new InvalidOperationException("缺少参数 pattern");
        var timeout = McpHttpServer.ArgInt(args, "timeout_ms", 15000);
        var caseSensitive = McpHttpServer.ArgBool(args, "case_sensitive", false);

        var (text, matched) = Client.WaitUntil(pattern, timeout, caseSensitive);
        if (!matched)
            return $"等待 {timeout}ms 未出现「{pattern}」。已收到的内容：\n{TrimDump(text)}";
        return $"已等到「{pattern}」。收到的内容：\n{TrimDump(text)}";
    }

    private string Read(JsonElement args)
    {
        var lines = McpHttpServer.ArgInt(args, "lines", 0);
        if (lines > 0)
        {
            lines = Math.Min(lines, 5000);
            return FormatLines(Client.GetRecentLines(lines), $"最近 {lines} 行");
        }
        var from = McpHttpServer.ArgInt(args, "from_line", 0);
        if (from > 0)
        {
            var to = McpHttpServer.ArgInt(args, "to_line", 0);
            if (to < from) to = from;
            if (to - from + 1 > 5000) to = from + 4999;
            return FormatLines(Client.GetLines(from, to), $"第 {from}-{to} 行");
        }
        var timeout = McpHttpServer.ArgInt(args, "timeout_ms", 0);
        var data = timeout > 0 ? Client.WaitUntil("\u0001", timeout, true).Text + ReadPending() : Client.ReadPending();
        if (data.Length == 0)
            return timeout > 0 ? $"等待 {timeout}ms 未收到数据。" : "未读缓冲当前没有数据。";
        return $"读取到 {data.Length} 字符：\n{TrimDump(data)}";

        string ReadPending()
        {
            var extra = Client.ReadPending();
            return extra;
        }
    }

    private string FormatLines(List<(long No, string Line)> rows, string what)
    {
        if (rows.Count == 0)
            return $"行历史中没有满足条件的数据（{what}）。当前累计 {Client.TotalLines} 行（最早保留到第 {Client.FirstLineNo} 行）。";
        var sb = new StringBuilder();
        sb.Append($"telnet 返回 {what}，共 {rows.Count} 行（当前累计 {Client.TotalLines} 行）：");
        foreach (var (no, line) in rows)
            sb.Append('\n').Append("行").Append(no).Append(": ").Append(line);
        return sb.ToString();
    }

    private string Status()
    {
        var sb = new StringBuilder();
        if (Client.IsConnected)
        {
            sb.AppendLine($"连接：已连接 {Client.Host}:{Client.Port}（编码 {Client.EncodingName}）");
            sb.AppendLine($"接收行号：累计 {Client.TotalLines} 行（最早保留到第 {Client.FirstLineNo} 行）");
        }
        else
        {
            sb.AppendLine("连接：未连接");
        }
        sb.Append($"本次运行工具调用：{TotalCalls} 次。交互提示：命令通常要回车（newline 默认开）；等提示符用 telnet_read_until。");
        return sb.ToString();
    }
}
