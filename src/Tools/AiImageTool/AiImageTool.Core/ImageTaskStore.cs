using System.Text.Json;
using Toolkit.Shell.Storage;

namespace AiImageTool.Core;

/// <summary>可在程序重启后恢复的任务快照。API 密钥不写入此表，只保存站点 Id。</summary>
public sealed record ImageTaskSnapshot(
    string Id,
    long Created,
    Guid SiteId,
    Options Options,
    string Prompt,
    string Folder,
    bool Remember,
    string[] ReferenceFiles,
    string? Pair,
    string? Parent,
    string State,
    string Message,
    string? ResultId,
    string Source = "ui");

public static class ImageTaskStore
{
    private const int MaxTasks = 1000;
    private static readonly object Sync = new();
    private static bool _ready;
    private static string Root => Path.Combine(Path.GetDirectoryName(SqliteStore.DbPath)!, "aiimage");
    private static string ReferenceRoot => Path.Combine(Root, "taskrefs");

    private static void Ensure()
    {
        lock (Sync)
        {
            if (_ready) return;
            SqliteStore.Initialize();
            var result = SqliteStore.Execute("""
                CREATE TABLE IF NOT EXISTS aiimage_tasks (
                    id TEXT PRIMARY KEY,
                    created INTEGER NOT NULL,
                    site_id TEXT NOT NULL,
                    model TEXT NOT NULL,
                    prompt TEXT NOT NULL,
                    size TEXT NOT NULL,
                    quality TEXT NOT NULL,
                    format TEXT NOT NULL,
                    background TEXT NOT NULL,
                    count INTEGER NOT NULL,
                    folder TEXT NOT NULL,
                    remember INTEGER NOT NULL,
                    refs TEXT NOT NULL,
                    pair_id TEXT,
                    parent_id TEXT,
                    state TEXT NOT NULL,
                    message TEXT NOT NULL,
                    result_id TEXT,
                    source TEXT NOT NULL DEFAULT 'ui',
                    updated INTEGER NOT NULL
                );
                """);
            var columns = SqliteStore.Query("PRAGMA table_info(aiimage_tasks)");
            if (!columns.Any(row => string.Equals(row.GetValueOrDefault("name") as string, "source", StringComparison.OrdinalIgnoreCase)))
                SqliteStore.Execute("ALTER TABLE aiimage_tasks ADD COLUMN source TEXT NOT NULL DEFAULT 'ui'");
            _ready = true;
        }
    }

    public static string[] SaveReferences(string taskId, IReadOnlyList<byte[]> images)
    {
        if (images.Count == 0) return [];
        var dir = Path.Combine(ReferenceRoot, taskId);
        Directory.CreateDirectory(dir);
        var files = new string[images.Count];
        for (var i = 0; i < images.Count; i++)
        {
            var ext = ImageApi.Extension(images[i]);
            var path = Path.Combine(dir, $"ref-{i}.{ext}");
            File.WriteAllBytes(path, images[i]);
            files[i] = path;
        }
        return files;
    }

    public static byte[][] ReadReferences(IEnumerable<string> files)
    {
        var result = new List<byte[]>();
        foreach (var file in files)
        {
            if (!File.Exists(file)) throw new FileNotFoundException("任务参考图已不存在。", file);
            var bytes = File.ReadAllBytes(file);
            ImageApi.Extension(bytes);
            result.Add(bytes);
        }
        return result.ToArray();
    }

    public static void Upsert(ImageTaskSnapshot task)
    {
        Ensure();
        var sql = """
            INSERT INTO aiimage_tasks(id,created,site_id,model,prompt,size,quality,format,background,count,folder,remember,refs,pair_id,parent_id,state,message,result_id,source,updated)
            VALUES(@id,@created,@site,@model,@prompt,@size,@quality,@format,@background,@count,@folder,@remember,@refs,@pair,@parent,@state,@message,@result,@source,@updated)
            ON CONFLICT(id) DO UPDATE SET
              site_id=excluded.site_id,model=excluded.model,prompt=excluded.prompt,size=excluded.size,quality=excluded.quality,
              format=excluded.format,background=excluded.background,count=excluded.count,folder=excluded.folder,remember=excluded.remember,
              refs=excluded.refs,pair_id=excluded.pair_id,parent_id=excluded.parent_id,state=excluded.state,message=excluded.message,
              result_id=excluded.result_id,source=excluded.source,updated=excluded.updated;
            """;
        var changed = SqliteStore.Execute(sql,
            ("@id", task.Id), ("@created", task.Created), ("@site", task.SiteId.ToString("D")),
            ("@model", task.Options.Model), ("@prompt", task.Prompt), ("@size", task.Options.Size),
            ("@quality", task.Options.Quality), ("@format", task.Options.Format), ("@background", task.Options.Background),
            ("@count", task.Options.Count), ("@folder", task.Folder), ("@remember", task.Remember ? 1 : 0),
            ("@refs", JsonSerializer.Serialize(task.ReferenceFiles)), ("@pair", task.Pair), ("@parent", task.Parent),
            ("@state", task.State), ("@message", task.Message), ("@result", task.ResultId),
            ("@source", task.Source), ("@updated", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        SqliteStore.Execute("DELETE FROM aiimage_tasks WHERE id IN (SELECT id FROM aiimage_tasks ORDER BY updated DESC LIMIT -1 OFFSET @max)", ("@max", MaxTasks));
    }

    public static ImageTaskSnapshot[] LoadOpen(string? source = null)
    {
        Ensure();
        var rows = source == null
            ? SqliteStore.Query("SELECT * FROM aiimage_tasks WHERE state IN ('Waiting','Running','Stopping','Saving') ORDER BY created ASC")
            : SqliteStore.Query("SELECT * FROM aiimage_tasks WHERE source=@source AND state IN ('Waiting','Running','Stopping','Saving') ORDER BY created ASC", ("@source", source));
        return rows.Select(Read).Where(x => x != null).Cast<ImageTaskSnapshot>().ToArray();
    }

    public static ImageTaskSnapshot[] LoadRecent(int max = 100, string? source = null)
    {
        Ensure();
        var rows = source == null
            ? SqliteStore.Query("SELECT * FROM aiimage_tasks ORDER BY updated DESC LIMIT @max", ("@max", Math.Clamp(max, 1, MaxTasks)))
            : SqliteStore.Query("SELECT * FROM aiimage_tasks WHERE source=@source ORDER BY updated DESC LIMIT @max", ("@source", source), ("@max", Math.Clamp(max, 1, MaxTasks)));
        return rows.Select(Read).Where(x => x != null).Cast<ImageTaskSnapshot>().ToArray();
    }

    public static void ReleaseReferences(string taskId)
    {
        try { Directory.Delete(Path.Combine(ReferenceRoot, taskId), true); } catch { }
    }

    public static void Remove(string id)
    {
        Ensure();
        SqliteStore.Execute("DELETE FROM aiimage_tasks WHERE id=@id", ("@id", id));
        ReleaseReferences(id);
    }

    private static ImageTaskSnapshot? Read(Dictionary<string, object?> row)
    {
        try
        {
            if (row.GetValueOrDefault("id") is not string id || !Guid.TryParse(row.GetValueOrDefault("site_id") as string, out var site)) return null;
            var refs = row.GetValueOrDefault("refs") as string ?? "[]";
            return new ImageTaskSnapshot(id, Number(row, "created"), site,
                new(Text(row, "model"), Text(row, "size"), Text(row, "quality"), Text(row, "format"), Text(row, "background"),
                    Math.Clamp((int)Number(row, "count"), 1, 4)), Text(row, "prompt"), Text(row, "folder"),
                Number(row, "remember") != 0, JsonSerializer.Deserialize<string[]>(refs) ?? [],
                NullableText(row, "pair_id"), NullableText(row, "parent_id"), Text(row, "state"), Text(row, "message"), NullableText(row, "result_id"),
                Text(row, "source"));
        }
        catch { return null; }
    }

    private static long Number(Dictionary<string, object?> row, string key) => row.GetValueOrDefault(key) switch
    {
        long value => value,
        int value => value,
        double value => (long)value,
        _ => 0,
    };
    private static string Text(Dictionary<string, object?> row, string key) => row.GetValueOrDefault(key) as string ?? "";
    private static string? NullableText(Dictionary<string, object?> row, string key) => row.GetValueOrDefault(key) as string;
}
