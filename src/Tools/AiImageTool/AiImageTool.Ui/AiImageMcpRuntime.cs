using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiImageTool.Core;
using Toolkit.Shell.Mcp;
using Toolkit.Shell.Storage;

namespace AiImageTool.Ui;

/// <summary>AI 绘图的 MCP 能力。生成工具是同步调用，响应会明确说明可能产生 API 费用。</summary>
public sealed class AiImageMcpRuntime : IMcpServiceDefinition
{
    public static AiImageMcpRuntime Instance { get; } = new();
    private const string EnabledKey = "mcp.aiimage.enabled";
    private volatile bool _enabled = SettingsStore.Get(EnabledKey, false);
    private long _calls;
    private AiImageMcpRuntime() { }

    public string Id => "aiimage";
    public string Name => "AI 绘图";
    public string Description => "查询已配置的绘图模型、生成图片并读取作品历史。生成调用可能产生 API 费用。";
    public bool Enabled => _enabled;
    public long TotalCalls => Interlocked.Read(ref _calls);
    public event Action? StateChanged;

    private static readonly string[] Names = ["aiimage_list_models", "aiimage_generate", "aiimage_history"];

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        SettingsStore.Set(EnabledKey, enabled);
        StateChanged?.Invoke();
    }

    public JsonArray BuildTools()
    {
        var tools = new JsonArray
        {
            Tool("aiimage_list_models", "列出已配置的 AI 绘图站点和模型", new JsonObject()),
            Tool("aiimage_generate", "生成图片。此调用会向选定站点发送请求，可能产生 API 费用；调用前请确认提示词、站点和模型。", new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["site_id"] = new JsonObject { ["type"] = "string", ["description"] = "可选，站点 GUID；省略时使用默认站点" },
                    ["model"] = new JsonObject { ["type"] = "string" },
                    ["prompt"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 10000 },
                    ["size"] = new JsonObject { ["type"] = "string" },
                    ["quality"] = new JsonObject { ["type"] = "string" },
                    ["format"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("png", "jpeg", "webp") },
                    ["count"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 4 },
                    ["confirm_charge"] = new JsonObject { ["type"] = "boolean", ["description"] = "必须为 true，确认允许发送可能计费的生成请求" }
                },
                ["required"] = new JsonArray("prompt", "confirm_charge"),
                ["additionalProperties"] = false
            }),
            Tool("aiimage_history", "读取最近保存的绘图作品摘要", new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["limit"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50 } },
                ["additionalProperties"] = false
            })
        };
        return tools;
    }

    private static JsonObject Tool(string name, string description, JsonObject schema) =>
        new() { ["name"] = name, ["description"] = description, ["inputSchema"] = schema };

    public string ExecuteTool(string name, JsonElement args) => ExecuteResult(name, args).Text;

    public McpToolResult ExecuteResult(string name, JsonElement args)
    {
        if (!Enabled || !Names.Contains(name, StringComparer.Ordinal)) throw new InvalidOperationException("AI 绘图 MCP 能力未启用或工具不存在。");
        try
        {
            var result = name switch
            {
                "aiimage_list_models" => ListModels(),
                "aiimage_generate" => Generate(args),
                "aiimage_history" => History(args),
                _ => throw new InvalidOperationException("未知 AI 绘图工具。")
            };
            return result;
        }
        finally
        {
            Interlocked.Increment(ref _calls);
            StateChanged?.Invoke();
        }
    }

    public void OnToolCalled(string name, JsonElement args, string result, bool isError) { }

    private static McpToolResult ListModels()
    {
        var sites = ImageStore.ReadSites();
        var data = sites.Select(s => new { id = s.Id, name = s.Name, enabled = s.Enabled, @default = s.Default, address = s.Address }).ToArray();
        return new(JsonSerializer.Serialize(new { sites = data, count = data.Length }));
    }

    private static McpToolResult History(JsonElement args)
    {
        var limit = Number(args, "limit", 20, 1, 50);
        var works = ImageStore.History().Take(limit).Select(w => new
        {
            id = w.Id, created = w.Created, site = w.SiteName, model = w.Options.Model,
            file = w.File, seconds = w.Seconds, references = w.References, favorite = w.Favorite
        });
        return new(JsonSerializer.Serialize(works));
    }

    private static McpToolResult Generate(JsonElement args)
    {
        if (!Bool(args, "confirm_charge")) throw new InvalidOperationException("生成请求可能产生 API 费用，请将 confirm_charge 设置为 true 后重试。");
        var prompt = String(args, "prompt", true)!;
        var sites = ImageStore.ReadSites();
        var site = SelectSite(sites, args);
        var model = String(args, "model", false) ?? site.Default;
        if (!site.Enabled.Contains(model, StringComparer.Ordinal)) throw new InvalidOperationException("所选模型未在站点中启用。");
        var options = new Options(model, String(args, "size", false) ?? "", String(args, "quality", false) ?? "",
            String(args, "format", false) ?? "", "", Number(args, "count", 1, 1, 4));
        var started = Stopwatch.StartNew();
        var images = ImageApi.Generate(site, options, prompt, [], default).GetAwaiter().GetResult();
        var saved = images.Select(bytes => ImageStore.Save(site, options, prompt, 0, started.Elapsed.TotalSeconds, ImageStore.DefaultFolder, bytes)).ToArray();
        var first = images[0];
        return new(JsonSerializer.Serialize(new
        {
            submitted = true, charged_possible = true, site = site.Name, model,
            count = saved.Length, works = saved.Select(w => new { w.Id, w.File })
        }), first);
    }

    private static Site SelectSite(Site[] sites, JsonElement args)
    {
        var id = String(args, "site_id", false);
        var site = id != null && Guid.TryParse(id, out var guid) ? sites.FirstOrDefault(s => s.Id == guid) : sites.FirstOrDefault(s => s.Default.Length > 0);
        return site ?? throw new InvalidOperationException("没有可用的 AI 绘图站点，请先在 AI 绘图设置中添加并测试站点。");
    }

    private static string? String(JsonElement args, string name, bool required)
    {
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString()?.Trim();
            if (!string.IsNullOrEmpty(text)) return text;
        }
        if (required) throw new ArgumentException("缺少参数：" + name);
        return null;
    }

    private static bool Bool(JsonElement args, string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int Number(JsonElement args, string name, int fallback, int min, int max)
    {
        if (!args.TryGetProperty(name, out var value)) return fallback;
        if (!value.TryGetInt32(out var number) || number < min || number > max) throw new ArgumentException($"{name} 必须在 {min} 到 {max} 之间。");
        return number;
    }
}
