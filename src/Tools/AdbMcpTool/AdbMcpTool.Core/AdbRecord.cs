using Toolkit.Shell.Storage;

namespace AdbMcpTool.Core;

public sealed record AdbRecord(long Time, string Source, string Label, bool Ok, int Milliseconds)
{
    public string Display => $"{DateTimeOffset.FromUnixTimeMilliseconds(Time).LocalDateTime:HH:mm:ss}   {Source}   {Label}   {(Ok ? "✔" : "✘ 失败")}" +
        (Milliseconds > 0 ? $"  {Milliseconds} ms" : "");
}

public sealed partial class AdbMcpRuntime
{
    private const int Limit = 2000;
    private readonly List<AdbRecord> _records = [];
    private bool _loaded;
    private void EnsureHistory()
    {
        if (_loaded) return;
        _loaded = true;
        SqliteStore.Execute("CREATE TABLE IF NOT EXISTS adb_records(id INTEGER PRIMARY KEY AUTOINCREMENT,ts INTEGER,source TEXT,label TEXT,ok INTEGER,ms INTEGER)");
        foreach (var r in SqliteStore.Query("SELECT * FROM adb_records ORDER BY id DESC LIMIT @n", ("@n", Limit)))
            _records.Add(new(Convert.ToInt64(r["ts"]), r["source"] as string ?? "", r["label"] as string ?? "", Convert.ToBoolean(r["ok"]), Convert.ToInt32(r["ms"])));
    }
    public AdbRecord[] History()
    {
        lock (_records) { EnsureHistory(); return _records.ToArray(); }
    }
    public void Record(string source, string label, bool ok = true, int ms = 0)
    {
        lock (_records)
        {
            EnsureHistory();
            var item = new AdbRecord(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), source, label, ok, ms);
            _records.Insert(0, item);
            if (_records.Count > Limit) _records.RemoveAt(Limit);
            SqliteStore.ExecuteBatch([
                ("INSERT INTO adb_records(ts,source,label,ok,ms) VALUES(@t,@s,@l,@o,@m)", [("@t", item.Time), ("@s", source), ("@l", label), ("@o", ok), ("@m", ms)]),
                ("DELETE FROM adb_records WHERE id <= (SELECT id FROM adb_records ORDER BY id DESC LIMIT 1 OFFSET @n)", [("@n", Limit)])]);
        }
        Changed?.Invoke();
    }
    public void Clear()
    {
        lock (_records)
        {
            EnsureHistory();
            SqliteStore.Execute("DELETE FROM adb_records");
            _records.Clear();
        }
        Changed?.Invoke();
    }
}
