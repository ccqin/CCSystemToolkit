using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolkit.Shell.Storage;

/// <summary>
/// 界面偏好与小设置（非隐私）：统一 SQLite 库里的 settings 表，一项一行（键 → JSON）。
/// 令牌、密码这类隐私信息不要放这里（它们在各自的文件里）；记录、历史这类会不断增长的数据各工具自建表。
/// 读写必须用同一套 JsonSerializerOptions（见 AGENTS.md 踩坑 12）。
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static bool _tableReady;

    private static void EnsureTable()
    {
        if (_tableReady) return;
        SqliteStore.Initialize();
        SqliteStore.Execute("CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);");
        _tableReady = true;
    }

    /// <summary>取某一项的原始 JSON；没有返回 null。</summary>
    public static string? Get(string key)
    {
        try
        {
            EnsureTable();
            var rows = SqliteStore.Query("SELECT value FROM settings WHERE key = @key;", ("@key", key));
            return rows.Count > 0 && rows[0].GetValueOrDefault("value") is string value ? value : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>写入（覆盖）某一项；value 为 null 表示删除。</summary>
    public static void Set(string key, string? value)
    {
        try
        {
            EnsureTable();
            if (value is null)
            {
                SqliteStore.Execute("DELETE FROM settings WHERE key = @key;", ("@key", key));
                return;
            }
            SqliteStore.Execute(
                """
                INSERT INTO settings(key, value) VALUES(@key, @value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """,
                ("@key", key), ("@value", value));
        }
        catch
        {
            // 库不可用时设置记不住，不影响本次运行
        }
    }

    /// <summary>取某一项并反序列化；没有或读坏了返回 fallback。</summary>
    public static T? Get<T>(string key, T? fallback = default)
    {
        var json = Get(key);
        if (json is null) return fallback;
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOpts) ?? fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    /// <summary>把某一项序列化后写入。</summary>
    public static void Set<T>(string key, T? value) =>
        Set(key, value is null ? null : JsonSerializer.Serialize(value, JsonOpts));
}
