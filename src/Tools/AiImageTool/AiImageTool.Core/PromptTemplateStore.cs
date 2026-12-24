using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Toolkit.Shell.Storage;

namespace AiImageTool.Core;

public sealed record PromptTemplate(
    string Id,
    string Name,
    string Category,
    string Text,
    bool Favorite,
    DateTime Created,
    DateTime Updated)
{
    public string Tags { get; init; } = "";
    public string DisplayName => Favorite ? "★ " + Name : Name;
    public string Variables => string.Join("、", Regex.Matches(Text, @"\{\{\s*([^{}]+?)\s*\}\}").Select(m => m.Groups[1].Value.Trim()).Distinct());
}

public static class PromptTemplateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
    private static string PathName => Path.Combine(Path.GetDirectoryName(SqliteStore.DbPath)!, "aiimage", "templates.json");

    public static PromptTemplate[] Defaults =>
    [
        New("产品摄影", "产品摄影", "极简产品摄影，主体为……，柔和侧光，浅灰色背景，细腻的材质和自然投影。"),
        New("手机壁纸", "壁纸", "竖版手机壁纸，远山、薄雾和日出，顶部留白，层次分明，无文字。"),
        New("应用图标", "设计", "为……设计简洁的应用图标，圆角、清晰轮廓、低饱和渐变，居中构图。"),
        New("变量示例", "模板", "主体：{{主体}}\n场景：{{场景}}\n风格：{{风格}}\n补充要求：{{细节}}"),
    ];

    public static PromptTemplate[] Read()
    {
        if (!File.Exists(PathName)) return Defaults;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(PathName));
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var result = JsonSerializer.Deserialize<PromptTemplate[]>(doc.RootElement.GetRawText(), JsonOptions) ?? [];
                return result.Length == 0 ? Defaults : result;
            }
            // 兼容首版的 { "名称": "提示词" } 格式。
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var now = DateTime.Now;
                return doc.RootElement.EnumerateObject().Select(p => new PromptTemplate(
                    Guid.NewGuid().ToString("N"), p.Name, "未分类", p.Value.GetString() ?? "", false, now, now)).ToArray();
            }
            throw new JsonException();
        }
        catch (JsonException)
        {
            File.Copy(PathName, PathName + ".bad.bak", true);
            return Defaults;
        }
    }

    public static void Save(IEnumerable<PromptTemplate> templates)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        AtomicFile.WriteAllText(PathName, JsonSerializer.Serialize(templates.OrderBy(t => t.Category).ThenByDescending(t => t.Favorite).ThenBy(t => t.Name), JsonOptions));
    }

    public static PromptTemplate[] Import(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            return JsonSerializer.Deserialize<PromptTemplate[]>(doc.RootElement.GetRawText(), JsonOptions) ?? [];
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var now = DateTime.Now;
            return doc.RootElement.EnumerateObject().Select(p => new PromptTemplate(
                Guid.NewGuid().ToString("N"), p.Name, "导入", p.Value.GetString() ?? "", false, now, now)).ToArray();
        }
        throw new InvalidDataException("提示词文件必须是模板数组或“名称→提示词”对象。");
    }

    public static void Export(string path, IEnumerable<PromptTemplate> templates)
        => AtomicFile.WriteAllText(path, JsonSerializer.Serialize(templates, JsonOptions));

    public static PromptTemplate New(string name, string category, string text) =>
        new(Guid.NewGuid().ToString("N"), name, category, text, false, DateTime.Now, DateTime.Now);
}
