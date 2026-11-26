using System.Text.Json;
using Toolkit.Shell.Storage;

namespace GitMirror.Core;

/// <summary>
/// 同步记录持久化：统一 SQLite 库（toolkit.db，见 Toolkit.Shell 的 SqliteStore）里的 gitmirror_records 表。
/// 每条记录是一次同步 / 预览 / 整理更新内容任务的结果，或一条操作说明（站点增删改、保存上游地址、清理缓存……）。
/// 启动时由 <see cref="GitMirrorRuntime"/> 读回，所以重启后「同步记录」和每个项目上次的同步状态都还在。
/// </summary>
public static class GitMirrorRecordStore
{
    /// <summary>库里最多留这么多条，超出删最旧的（每条带明细，几千条足够回溯很久，也不会把库撑大）。</summary>
    private const int KeepRows = 5000;

    /// <summary>单条明细最多留的字符数。</summary>
    private const int MaxDetailChars = 20_000;

    private static bool _tableReady;

    private static void EnsureTable()
    {
        if (_tableReady) return;
        SqliteStore.Initialize();
        SqliteStore.Execute("""
            CREATE TABLE IF NOT EXISTS gitmirror_records (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                ts           INTEGER NOT NULL,
                kind         INTEGER NOT NULL,
                message      TEXT    NOT NULL,
                detail       TEXT    NOT NULL DEFAULT '',
                site_id      TEXT,
                project_id   INTEGER,
                project_path TEXT,
                result       TEXT
            );
            """);
        SqliteStore.Execute("CREATE INDEX IF NOT EXISTS idx_gitmirror_records_ts ON gitmirror_records(ts);");
        _tableReady = true;
    }

    /// <summary>追加一条记录。落库失败不影响内存里的记录（SqliteStore 内部已经兜底）。</summary>
    public static void Append(GitMirrorLogItem item)
    {
        try
        {
            EnsureTable();
            // 整理更新内容的任务只当一条说明存（不记项目与结果）：读回时不该顶掉项目的同步 / 预览状态
            var isJob = item.Job is { AnalyzeOnly: false } && item.Result is not null;
            // 任务结果整体存 JSON：以后给 SyncResult 加字段不用改表（缺字段的旧记录按默认值读回）
            SqliteStore.Execute(
                """
                INSERT INTO gitmirror_records(ts, kind, message, detail, site_id, project_id, project_path, result)
                VALUES(@ts, @kind, @message, @detail, @siteId, @projectId, @projectPath, @result);
                """,
                ("@ts", new DateTimeOffset(item.Time).ToUnixTimeMilliseconds()),
                ("@kind", (int)item.Kind),
                ("@message", item.Message),
                ("@detail", item.Detail.Length > MaxDetailChars ? item.Detail[..MaxDetailChars] : item.Detail),
                ("@siteId", isJob ? item.Job!.SiteId : null),
                ("@projectId", isJob ? item.Job!.ProjectId : null),
                ("@projectPath", isJob ? item.Job!.ProjectPath : null),
                ("@result", isJob ? JsonSerializer.Serialize(item.Result) : null));
            // 超出上限的部分删掉最旧的（按自增 id，等于按时间）
            SqliteStore.Execute(
                "DELETE FROM gitmirror_records WHERE id <= (SELECT MAX(id) FROM gitmirror_records) - @keep;",
                ("@keep", KeepRows));
        }
        catch
        {
            // 记录落库不是关键路径：数据库不可用时照样能同步
        }
    }

    /// <summary>读回最近的 max 条，按时间从旧到新排好。</summary>
    public static List<GitMirrorLogItem> LoadRecent(int max)
    {
        var items = new List<GitMirrorLogItem>();
        try
        {
            EnsureTable();
            var rows = SqliteStore.Query(
                "SELECT ts, kind, message, detail, site_id, project_id, project_path, result FROM gitmirror_records ORDER BY id DESC LIMIT @max;",
                ("@max", max));
            // 查出来是最新的在前：倒过来，调用方按时间顺序加进去
            for (var i = rows.Count - 1; i >= 0; i--)
            {
                if (Read(rows[i]) is { } item) items.Add(item);
            }
        }
        catch
        {
        }
        return items;
    }

    /// <summary>清空全部记录（含以前打开时留下的）。</summary>
    public static void Clear()
    {
        try
        {
            EnsureTable();
            SqliteStore.Execute("DELETE FROM gitmirror_records;");
        }
        catch
        {
        }
    }

    private static GitMirrorLogItem? Read(Dictionary<string, object?> row)
    {
        static string Str(Dictionary<string, object?> row, string key) => row.TryGetValue(key, out var v) && v is string s ? s : "";
        static long Long(Dictionary<string, object?> row, string key) => row.TryGetValue(key, out var v) && v is long l ? l : 0;

        var item = new GitMirrorLogItem
        {
            Time = DateTimeOffset.FromUnixTimeMilliseconds(Long(row, "ts")).LocalDateTime,
            Kind = (GitMirrorLogKind)Math.Clamp(Long(row, "kind"), 0, (int)GitMirrorLogKind.Info),
            Message = Str(row, "message"),
            Detail = Str(row, "detail"),
        };
        if (row.GetValueOrDefault("project_id") is not long projectId) return item;

        // 任务结果读不回来（旧版本写的、格式变了）就当成一条纯说明，不影响其它记录
        try
        {
            var json = Str(row, "result");
            if (json.Length > 0 && JsonSerializer.Deserialize<SyncResult>(json) is { } result)
            {
                item = new GitMirrorLogItem
                {
                    Time = item.Time,
                    Kind = item.Kind,
                    Message = item.Message,
                    Detail = item.Detail,
                    Result = result,
                    Job = new SyncJob
                    {
                        SiteId = Str(row, "site_id"),
                        ProjectId = (int)projectId,
                        ProjectPath = Str(row, "project_path"),
                    },
                };
            }
        }
        catch (JsonException)
        {
        }
        return item;
    }
}
