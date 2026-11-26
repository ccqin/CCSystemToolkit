using System.Threading.Channels;
using Toolkit.Shell.Storage;

namespace SerialMcpTool.Core;

/// <summary>
/// 串口监控记录持久化：统一 SQLite 库（toolkit.db）里的 serial_records 表，重启后由 <see cref="SerialMcpRuntime"/> 读回。
/// 串口数据来得密（高波特率下每秒上百条），所以先进队列、由后台任务攒成一批再写，不拖慢收发线程。
/// 库里最多留 5000 条；单条数据最多留 64 KB。
/// </summary>
internal static class SerialRecordStore
{
    private const int KeepRows = 5000;
    private const int MaxDataBytes = 64 * 1024;
    private const int BatchSize = 100;

    /// <summary>每写多少批清理一次超量的旧记录。</summary>
    private const int PruneEveryBatches = 50;

    /// <summary>队列里的「清空」标记：排在它前面的照常写入、写完后清表，排在它后面的照常写入——顺序不会乱。</summary>
    private static readonly SerialTrafficItem ClearMarker = new() { Direction = SerialDirection.Error, Message = "\0清空" };

    private static readonly Channel<SerialTrafficItem> Queue = Channel.CreateUnbounded<SerialTrafficItem>(
        new UnboundedChannelOptions { SingleReader = true });

    private static readonly Task Writer = Task.Run(DrainAsync);

    private static bool _tableReady;

    /// <summary>排队写入一条（立即返回，不阻塞收发线程）。</summary>
    public static void Append(SerialTrafficItem item) => Queue.Writer.TryWrite(item);

    /// <summary>清空库里的全部记录（排在本轮「清空」之前写入的记录照常落库后再清）。</summary>
    public static void Clear() => Queue.Writer.TryWrite(ClearMarker);

    /// <summary>读回最近的 max 条，按时间从旧到新排好。</summary>
    public static List<SerialTrafficItem> LoadRecent(int max)
    {
        var items = new List<SerialTrafficItem>();
        try
        {
            EnsureTable();
            var rows = SqliteStore.Query(
                "SELECT ts, direction, data, message FROM serial_records ORDER BY id DESC LIMIT @max;", ("@max", max));
            for (var i = rows.Count - 1; i >= 0; i--)
            {
                var row = rows[i];
                if (row.GetValueOrDefault("ts") is not long ts) continue;
                var kinds = Enum.GetValues<SerialDirection>().Length;
                items.Add(new SerialTrafficItem
                {
                    Time = DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime,
                    Direction = (SerialDirection)Math.Clamp(row.GetValueOrDefault("direction") is long direction ? (int)direction : 0, 0, kinds - 1),
                    Data = row.GetValueOrDefault("data") as byte[],
                    Message = row.GetValueOrDefault("message") as string ?? "",
                });
            }
        }
        catch
        {
        }
        return items;
    }

    private static async Task DrainAsync()
    {
        var batch = new List<(string Sql, (string Name, object? Value)[] Args)>(BatchSize);
        var sincePrune = 0;
        while (await Queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (batch.Count < BatchSize && Queue.Reader.TryRead(out var item))
            {
                if (ReferenceEquals(item, ClearMarker))
                {
                    Flush(batch);
                    sincePrune = 0;
                    try
                    {
                        EnsureTable();
                        SqliteStore.Execute("DELETE FROM serial_records;");
                    }
                    catch
                    {
                    }
                    continue;
                }
                var data = item.Data is { Length: > MaxDataBytes } big ? big[..MaxDataBytes] : item.Data;
                batch.Add((
                    "INSERT INTO serial_records(ts, direction, data, message) VALUES(@ts, @direction, @data, @message);",
                    [
                        ("@ts", new DateTimeOffset(item.Time).ToUnixTimeMilliseconds()),
                        ("@direction", (int)item.Direction),
                        ("@data", (object?)data),
                        ("@message", item.Message),
                    ]));
            }
            Flush(batch);
            if (++sincePrune >= PruneEveryBatches)
            {
                sincePrune = 0;
                try
                {
                    SqliteStore.Execute(
                        "DELETE FROM serial_records WHERE id <= (SELECT MAX(id) FROM serial_records) - @keep;",
                        ("@keep", KeepRows));
                }
                catch
                {
                }
            }
        }
    }

    private static void Flush(List<(string Sql, (string Name, object? Value)[] Args)> batch)
    {
        if (batch.Count == 0) return;
        try
        {
            EnsureTable();
            SqliteStore.ExecuteBatch(batch);
        }
        catch
        {
            // 这一批写不进去（库不可用）：不影响界面上的监控
        }
        batch.Clear();
    }

    private static void EnsureTable()
    {
        if (_tableReady) return;
        SqliteStore.Initialize();
        SqliteStore.Execute("""
            CREATE TABLE IF NOT EXISTS serial_records (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                ts        INTEGER NOT NULL,
                direction INTEGER NOT NULL,
                data      BLOB,
                message   TEXT    NOT NULL DEFAULT ''
            );
            """);
        SqliteStore.Execute("CREATE INDEX IF NOT EXISTS idx_serial_records_ts ON serial_records(ts);");
        _tableReady = true;
    }
}
