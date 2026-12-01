using System.Threading.Channels;
using System.Text.Json;
using System.Text.Json.Serialization;
using Toolkit.Shell.Storage;

namespace TelnetMcpTool.Core;

/// <summary>
/// telnet 监控记录持久化：toolkit.db 的 telnet_records 表，重启后由 TelnetMcpRuntime 读回。
/// 仿 SerialRecordStore：先进队列、后台攒批写；库里最多留 5000 条（AI 调用 / 系统提示行照存）。
/// </summary>
internal static class TelnetRecordStore
{
    private const int KeepRows = 5000;
    private const int BatchSize = 100;
    private const int PruneEveryBatches = 50;

    private static readonly TelnetTrafficItem ClearMarker = new() { Direction = TelnetDirection.Error, Message = "\0清空" };

    private static readonly Channel<TelnetTrafficItem> Queue = Channel.CreateUnbounded<TelnetTrafficItem>(
        new UnboundedChannelOptions { SingleReader = true });

    private static readonly Task Writer = Task.Run(DrainAsync);

    private static bool _tableReady;

    /// <summary>读写必须同一套 options（AGENTS 踩坑 12）。</summary>
    private static readonly JsonSerializerOptions JsonOpts = new() { Converters = { new JsonStringEnumConverter() } };

    public static void Append(TelnetTrafficItem item) => Queue.Writer.TryWrite(item);

    public static void Clear() => Queue.Writer.TryWrite(ClearMarker);

    /// <summary>读回最近 max 条，从旧到新。</summary>
    public static List<TelnetTrafficItem> LoadRecent(int max)
    {
        var items = new List<TelnetTrafficItem>();
        try
        {
            EnsureTable();
            var rows = SqliteStore.Query(
                "SELECT ts, direction, data, message FROM telnet_records ORDER BY id DESC LIMIT @max;", ("@max", max));
            for (var i = rows.Count - 1; i >= 0; i--)
            {
                var row = rows[i];
                if (row.GetValueOrDefault("ts") is not long ts) continue;
                var kinds = Enum.GetValues<TelnetDirection>().Length;
                items.Add(new TelnetTrafficItem
                {
                    Time = DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime,
                    Direction = (TelnetDirection)Math.Clamp(
                        row.GetValueOrDefault("direction") is long d ? (int)d : 0, 0, kinds - 1),
                    Data = row.GetValueOrDefault("data") as string,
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
                        SqliteStore.Execute("DELETE FROM telnet_records;");
                    }
                    catch { }
                    continue;
                }
                batch.Add((
                    "INSERT INTO telnet_records(ts, direction, data, message) VALUES(@ts, @dir, @data, @msg)",
                    new (string, object?)[]
                    {
                        ("@ts", new DateTimeOffset(item.Time).ToUnixTimeMilliseconds()),
                        ("@dir", (int)item.Direction),
                        ("@data", item.Data is null ? DBNull.Value : item.Data.Length > 8000 ? item.Data[..8000] : item.Data),
                        ("@msg", item.Message.Length > 2000 ? item.Message[..2000] : item.Message),
                    }));
            }
            Flush(batch);
            if (++sincePrune >= PruneEveryBatches)
            {
                sincePrune = 0;
                try
                {
                    EnsureTable();
                    SqliteStore.Execute(
                        "DELETE FROM telnet_records WHERE id <= (SELECT id FROM telnet_records ORDER BY id DESC LIMIT 1 OFFSET @keep);",
                        ("@keep", KeepRows));
                }
                catch { }
            }
        }

        static void Flush(List<(string Sql, (string Name, object? Value)[] Args)> batch)
        {
            if (batch.Count == 0) return;
            try
            {
                EnsureTable();
                SqliteStore.ExecuteBatch(batch);
            }
            catch { }
            batch.Clear();
        }
    }

    private static void EnsureTable()
    {
        if (_tableReady) return;
        SqliteStore.Initialize();
        SqliteStore.Execute("""
            CREATE TABLE IF NOT EXISTS telnet_records (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                ts        INTEGER NOT NULL,
                direction INTEGER NOT NULL,
                data      TEXT,
                message   TEXT NOT NULL
            );
            """);
        SqliteStore.Execute("CREATE INDEX IF NOT EXISTS idx_telnet_records_ts ON telnet_records(ts);");
        _tableReady = true;
    }
}
