using System.Text.Json;
using Toolkit.Shell.Storage;

namespace AiImageTool.Core;

public sealed record Work(string Id, DateTime Created, Guid SiteId, string SiteName, Options Options,
    string Prompt, string File, double Seconds, int References, bool Favorite = false, string? Pair = null, string? Parent = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string PromptPreview => string.IsNullOrWhiteSpace(Prompt) ? "（未记录提示词）" : Prompt.ReplaceLineEndings(" ").Trim();
    public string Label => $"{(Favorite ? "★ " : "")}{Created:MM-dd HH:mm} · {Options.Model}";
    public string ShortLabel => $"{(Favorite ? "★ " : "")}{Created:HH:mm}{(Pair != null ? " · 对比" : "")}";
    private static string Value(string s) => s.Length == 0 ? "自动" : s;
    public string Details => $"{Created:yyyy-MM-dd HH:mm:ss} · {SiteName} · {Options.Model} · {Seconds:F1} 秒\n" +
        $"尺寸 {Value(Options.Size)} · 质量 {Value(Options.Quality)} · 格式 {Value(Options.Format)} · 背景 {Value(Options.Background)} · 请求 {Options.Count} 张 · 参考图 {References} 张\n" +
        (Prompt.Length == 0 ? "（未记录提示词）" : Prompt);
}

public static class ImageStore
{
    private static readonly string Root = Path.Combine(Path.GetDirectoryName(SqliteStore.DbPath)!, "aiimage");
    public static string DefaultFolder => Path.Combine(Root, "images");
    private static string Sites => Path.Combine(Root, "sites.json");
    private static string Templates => Path.Combine(Root, "templates.json");
    private static string Metadata(string id) => Path.Combine(Root, "metadata", id + ".json");
    public static string Thumb(string id) => Path.Combine(Root, "thumbnails", id + ".png");

    private static T Load<T>(string path, T fallback)
    {
        if (!File.Exists(path)) return fallback;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new JsonException(); }
        catch (JsonException)
        {
            File.Copy(path, path + ".bad.bak", true);
            return fallback;
        }
    }

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(value));
    }

    public static Site[] ReadSites() => Load<Site[]>(Sites, []);
    public static void SaveSites(Site[] sites) => Write(Sites, sites);
    public static Dictionary<string, string> ReadTemplates() => Load(Templates, new Dictionary<string, string>
    {
        ["产品摄影"] = "极简产品摄影，主体为……，柔和侧光，浅灰色背景，细腻的材质和自然投影。",
        ["手机壁纸"] = "竖版手机壁纸，远山、薄雾和日出，顶部留白，层次分明，无文字。",
        ["应用图标"] = "为……设计简洁的应用图标，圆角、清晰轮廓、低饱和渐变，居中构图。"
    });
    public static void SaveTemplates(Dictionary<string, string> templates) => Write(Templates, templates);

    private static void Ensure() => SqliteStore.Execute("CREATE TABLE IF NOT EXISTS aiimage_records(id INTEGER PRIMARY KEY AUTOINCREMENT, ts INTEGER NOT NULL, uid TEXT UNIQUE NOT NULL)");

    public static List<Work> History()
    {
        Ensure();
        List<Work> works = [];
        foreach (var row in SqliteStore.Query("SELECT uid FROM aiimage_records ORDER BY id DESC LIMIT 2000"))
            if (row["uid"] is string id && Guid.TryParseExact(id, "N", out _) && Load<Work?>(Metadata(id), null) is { } work && work.Id == id)
                works.Add(work);
        return works;
    }

    public static Work Save(Site site, Options options, string prompt, int references, double seconds, string folder, byte[] bytes, string? pair = null, string? parent = null)
    {
        var now = DateTime.Now;
        var id = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(folder, now.ToString("yyyy-MM-dd"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{now:HHmmss}_{id}.{ImageApi.Extension(bytes)}");
        File.WriteAllBytes(path, bytes);
        var work = new Work(id, now, site.Id, site.Name, options, prompt, path, seconds, references, Pair: pair, Parent: parent);
        Update(work);
        Ensure();
        if (SqliteStore.Execute("INSERT INTO aiimage_records(ts,uid) VALUES(@ts,@uid)", ("@ts", DateTimeOffset.Now.ToUnixTimeMilliseconds()), ("@uid", id)) != 1)
            throw new IOException("原图已写入输出目录，但作品索引保存失败。");
        SqliteStore.Execute("DELETE FROM aiimage_records WHERE id <= (SELECT id FROM aiimage_records ORDER BY id DESC LIMIT 1 OFFSET 2000)");
        return work;
    }

    public static void Update(Work work) => Write(Metadata(work.Id), work);
    public static void Delete(Work work, bool original)
    {
        if (original) File.Delete(work.File);
        File.Delete(Thumb(work.Id));
        File.Delete(Metadata(work.Id));
        SqliteStore.Execute("DELETE FROM aiimage_records WHERE uid=@id", ("@id", work.Id));
    }
}
