using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toolkit.Shell.Mcp;
using Toolkit.Shell.Storage;

namespace AdbMcpTool.Core;

public sealed partial class AdbMcpRuntime : IMcpServiceDefinition
{
    private const string EnabledKey = "mcp.adb.enabled";
    private volatile bool _enabled = SettingsStore.Get(EnabledKey, false);
    private long _calls;
    public string Id => "adb";
    public string Name => "ADB 手机控制";
    public string Description => "查看和操作卡片中授权的 Android 设备，切换设备后需重新授权。";
    public bool Enabled => _enabled;
    public long TotalCalls => Interlocked.Read(ref _calls);
    public event Action? StateChanged;
    public void SetEnabled(bool enabled)
    {
        lock (_sync)
        {
            _enabled = enabled;
            if (!enabled) Revoke();
        }
        SettingsStore.Set(EnabledKey, enabled);
        StateChanged?.Invoke();
    }
    public void OnToolCalled(string name, JsonElement args, string result, bool isError)
    {
        Interlocked.Increment(ref _calls);
        StateChanged?.Invoke();
    }

    private static readonly Dictionary<string, (string Title, string[] Fields)> Tools = new()
    {
        ["adb_list_devices"] = ("列出设备及授权状态", []),
        ["adb_get_screen_size"] = ("获取当前截图宽高（像素）", []),
        ["adb_get_device_state"] = ("获取设备连接及电源状态", []),
        ["adb_screenshot"] = ("获取当前屏幕 PNG 图片", []),
        ["adb_tap"] = ("点击截图中的像素坐标", ["x", "y"]),
        ["adb_swipe"] = ("从起点滑动至终点，duration_ms 为 1–3000 毫秒", ["x1", "y1", "x2", "y2", "duration_ms"]),
        ["adb_send_key"] = ("发送常用系统按键", ["key"]),
        ["adb_input_text"] = ("输入普通英文、数字、空格和 . , / @ _ + : = -，禁止输入密码等敏感信息", ["text"]),
        ["adb_unlock_once"] = ("使用用户在本机准备的单次授权，向已显示的空白锁屏密码框提交一次。禁止索取或传入密码，不自动重试。", []),
        ["adb_wake"] = ("唤醒屏幕，不解锁", []),
        ["adb_get_action_history"] = ("读取最近 30 条 AI 操作摘要", [])
    };

    public JsonArray BuildTools()
    {
        var tools = new JsonArray();
        foreach (var (name, (title, fields)) in Tools)
        {
            var props = new JsonObject();
            if (name != "adb_list_devices") props["serial"] = new JsonObject { ["type"] = "string", ["description"] = "可选，必须匹配当前授权设备" };
            foreach (var field in fields)
                props[field] = field switch
                {
                    "key" => new JsonObject { ["type"] = "string", ["enum"] = JsonSerializer.SerializeToNode(AdbService.Keys) },
                    "text" => new JsonObject { ["type"] = "string", ["maxLength"] = 256 },
                    "duration_ms" => new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 3000 },
                    _ => new JsonObject { ["type"] = "integer", ["minimum"] = 0 }
                };
            tools.Add(new JsonObject { ["name"] = name, ["description"] = title,
                ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = props,
                    ["required"] = JsonSerializer.SerializeToNode(fields), ["additionalProperties"] = false } });
        }
        return tools;
    }

    public string ExecuteTool(string name, JsonElement args) => ExecuteResult(name, args).Text;
    public McpToolResult ExecuteResult(string name, JsonElement args)
    {
        if (!Enabled || !Tools.TryGetValue(name, out var tool)) throw new InvalidOperationException("未启用此工具");
        var started = Stopwatch.GetTimestamp();
        var done = false;
        var input = false;
        try
        {
            var result = Call(name, args, () => input = true).GetAwaiter().GetResult();
            done = true;
            return result;
        }
        catch (OperationCanceledException) { throw new InvalidOperationException("操作已取消，请确认设备授权"); }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("无法启动 ADB，请检查路径"); }
        finally
        {
            if (!input) Record("AI", name == "adb_input_text" ? "输入文本（已隐藏）" : tool.Title, done, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private async Task<McpToolResult> Call(string name, JsonElement args, Action input)
    {
        if (name == "adb_list_devices")
        {
            var list = await Devices(PathSetting, default).ConfigureAwait(false);
            if (Selected is { } current && !list.Contains(current.Connection)) Select(null);
            return new(JsonSerializer.Serialize(list.Select(d => new { d.Serial, d.Model, d.State, authorized = Authorized && Selected?.Connection == d })));
        }
        AdbDevice device;
        CancellationToken grant;
        lock (_sync)
        {
            if (_grant == null || _selected == null) throw new InvalidOperationException("请先在 ADB 卡片选择并授权设备");
            device = _selected;
            grant = _grant.Token;
        }
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("serial", out var serial) &&
            (serial.ValueKind != JsonValueKind.String || serial.GetString() != device.Serial)) throw new InvalidOperationException("设备与授权不匹配");
        int Number(string key) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= 0
            ? n : throw new ArgumentException("需要非负整数：" + key);
        string Text(string key) => McpHttpServer.ArgString(args, key) ?? throw new ArgumentException("缺少参数：" + key);
        switch (name)
        {
            case "adb_unlock_once":
                if (args.ValueKind == JsonValueKind.Object && args.EnumerateObject().Any(p => p.Name != "serial"))
                    throw new ArgumentException("只接受可选的设备序列号，禁止传入密码。");
                await UnlockOnce(device, grant).ConfigureAwait(false);
                return new("已提交一次，授权已清除。请确认解锁结果，不要重试。");
            case "adb_get_action_history":
                return new(string.Join('\n', History().Where(r => r.Source == "AI").Take(30).Select(r => r.Display)));
            case "adb_get_device_state":
                return new("已连接 · " + await Run(device, t => AdbService.Power(device, t), default, true, grant: grant).ConfigureAwait(false));
            case "adb_get_screen_size":
            case "adb_screenshot":
                var frame = await Capture(device, default, grant).ConfigureAwait(false);
                return new($"{frame.Width} × {frame.Height}", name == "adb_screenshot" ? frame.Png : null);
            case "adb_tap":
            case "adb_swipe":
                var tap = name == "adb_tap";
                int x = Number(tap ? "x" : "x1"), y = Number(tap ? "y" : "y1");
                int x2 = tap ? x : Number("x2"), y2 = tap ? y : Number("y2");
                int ms = tap ? 0 : Number("duration_ms");
                if (!tap && ms is < 1 or > 3000) throw new ArgumentException("滑动时间必须为 1–3000 毫秒");
                input();
                await Gesture(device, x, y, x2, y2, ms, default, grant).ConfigureAwait(false);
                break;
            case "adb_send_key":
            case "adb_wake":
                var key = name == "adb_wake" ? "WAKEUP" : Text("key");
                input();
                await Key(device, key, default, grant).ConfigureAwait(false);
                break;
            case "adb_input_text":
                var text = Text("text");
                input();
                await Input(device, "输入文本（已隐藏）", t => AdbService.Text(device, text, t), default, grant).ConfigureAwait(false);
                break;
            default: throw new InvalidOperationException("未知工具");
        }
        return new("操作成功");
    }
}
