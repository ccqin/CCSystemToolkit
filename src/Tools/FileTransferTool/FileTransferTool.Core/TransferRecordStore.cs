using Toolkit.Shell.Storage;

namespace FileTransferTool.Core;

/// <summary>
/// 传输记录持久化：统一 SQLite 库（toolkit.db）里的 transfer_records 表。
/// 每条记录 = 一次传输 / 一次 AI 调用 / 一条提示（AI 调用记录里的密码在写入前已替换成 ***）。
/// 启动时由 <see cref="TransferMcpRuntime"/> 读回，所以重启后「传输记录」页还在。
/// </summary>
internal static class TransferRecordStore
{
    /// <summary>库里最多留这么多条，超出删最旧的。</summary>
    private const int KeepRows = 5000;

    /// <summary>单条记录最多留的字符数。</summary>
    private const int MaxMessageChars = 4000;

    private static bool _tableReady;

    private static void EnsureTable()
    {
        if (_tableReady) return;
        SqliteStore.Initialize();
        SqliteStore.Execute("""
            CREATE TABLE IF NOT EXISTS transfer_records (
                id      INTEGER PRIMARY KEY AUTOINCREMENT,
                ts      INTEGER NOT NULL,
                kind    INTEGER NOT NULL,
                message TEXT    NOT NULL
            );
            """);
        SqliteStore.Execute("CREATE INDEX IF NOT EXISTS idx_transfer_records_ts ON transfer_records(ts);");
        _tableReady = true;
    }

    /// <summary>追加一条记录。落库失败不影响内存里的记录。</summary>
    public static void Append(TransferLogItem item)
    {
        try
        {
            EnsureTable();
            SqliteStore.Execute(
                "INSERT INTO transfer_records(ts, kind, message) VALUES(@ts, @kind, @message);",
                ("@ts", new DateTimeOffset(item.Time).ToUnixTimeMilliseconds()),
                ("@kind", (int)item.Kind),
                ("@message", item.Message.Length > MaxMessageChars ? item.Message[..MaxMessageChars] : item.Message));
            SqliteStore.Execute(
                "DELETE FROM transfer_records WHERE id <= (SELECT MAX(id) FROM transfer_records) - @keep;",
                ("@keep", KeepRows));
        }
        catch
        {
        }
    }

    /// <summary>读回最近的 max 条，按时间从旧到新排好。</summary>
    public static List<TransferLogItem> LoadRecent(int max)
    {
        var items = new List<TransferLogItem>();
        try
        {
            EnsureTable();
            var rows = SqliteStore.Query(
                "SELECT ts, kind, message FROM transfer_records ORDER BY id DESC LIMIT @max;", ("@max", max));
            for (var i = rows.Count - 1; i >= 0; i--)
            {
                var row = rows[i];
                if (row.GetValueOrDefault("ts") is not long ts || row.GetValueOrDefault("message") is not string message) continue;
                var kinds = Enum.GetValues<TransferLogKind>().Length;
                items.Add(new TransferLogItem
                {
                    Time = DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime,
                    Kind = (TransferLogKind)Math.Clamp(row.GetValueOrDefault("kind") is long kind ? (int)kind : 0, 0, kinds - 1),
                    Message = message,
                });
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
            SqliteStore.Execute("DELETE FROM transfer_records;");
        }
        catch
        {
        }
    }
}
