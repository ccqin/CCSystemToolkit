using System.Text.Json;
using Toolkit.Shell.Storage;

namespace Toolkit.Shell.Ai;

/// <summary>
/// 全局 AI API 档案库。含 DPAPI 密文的 JSON 文件放在用户数据目录（不写 toolkit.db）；
/// 原子替换、读坏留底、写失败向调用者抛出。默认档案 ID 与档案列表同文件更新。
/// </summary>
public static class AiProfileStore
{
    private sealed class Data
    {
        public List<AiProfile> Profiles { get; set; } = [];
        public string? DefaultId { get; set; }
    }

    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static Data _data = Load();
    public static string? LoadWarning { get; private set; }

    public static event Action? Changed;
    public static string StorePath => Path.Combine(Path.GetDirectoryName(SqliteStore.DbPath)!, "ai-profiles.json");
    public static IReadOnlyList<AiProfile> All { get { lock (Sync) return _data.Profiles.ToArray(); } }
    public static string? DefaultId { get { lock (Sync) return _data.DefaultId; } }
    public static AiProfile? Default { get { lock (Sync) return _data.Profiles.FirstOrDefault(p => p.Id == _data.DefaultId); } }
    public static AiProfile? Get(string id) { lock (Sync) return _data.Profiles.FirstOrDefault(p => p.Id == id); }

    private static Data Load()
    {
        var path = StorePath;
        if (!File.Exists(path)) return new Data();
        try { return JsonSerializer.Deserialize<Data>(File.ReadAllText(path), JsonOptions) ?? throw new JsonException("配置内容为空。"); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var backup = path + ".bad.bak";
            try { File.Copy(path, backup, true); }
            catch (Exception backupError)
            {
                LoadWarning = $"AI API 配置读取失败，且备份失败：{backupError.Message}";
                return new Data();
            }
            LoadWarning = $"AI API 配置读取失败；原文件已留底为 {Path.GetFileName(backup)}。请重新添加档案。";
            return new Data();
        }
    }

    private static void Persist(Data data) => AtomicFile.WriteAllText(StorePath, JsonSerializer.Serialize(data, JsonOptions));

    /// <summary>新增或覆盖档案；同一 ID 更新。保存失败不会改内存状态。</summary>
    public static void Save(AiProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Id) || string.IsNullOrWhiteSpace(profile.Name)) throw new ArgumentException("档案 ID 与名称不能为空。");
        if (string.IsNullOrWhiteSpace(profile.ProtectedApiKey)) throw new ArgumentException("请填写 API Key 并保存。");
        lock (Sync)
        {
            var next = new Data { Profiles = [.. _data.Profiles], DefaultId = _data.DefaultId };
            var index = next.Profiles.FindIndex(p => p.Id == profile.Id);
            if (index < 0) next.Profiles.Add(profile); else next.Profiles[index] = profile;
            if (next.DefaultId is null && !string.IsNullOrWhiteSpace(profile.Model)) next.DefaultId = profile.Id;
            Persist(next);
            _data = next;
        }
        Changed?.Invoke();
    }

    public static void SetDefault(string id)
    {
        lock (Sync)
        {
            var profile = _data.Profiles.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("找不到要设为默认的 AI API 档案。");
            if (string.IsNullOrWhiteSpace(profile.Model)) throw new InvalidOperationException("请先为档案填写默认模型 ID，再设为工具默认。");
            var next = new Data { Profiles = [.. _data.Profiles], DefaultId = id };
            Persist(next);
            _data = next;
        }
        Changed?.Invoke();
    }

    public static void Delete(string id)
    {
        lock (Sync)
        {
            var next = new Data { Profiles = _data.Profiles.Where(p => p.Id != id).ToList(), DefaultId = _data.DefaultId };
            if (next.DefaultId == id) next.DefaultId = next.Profiles.FirstOrDefault()?.Id;
            if (next.Profiles.Count == _data.Profiles.Count) return;
            Persist(next);
            _data = next;
        }
        Changed?.Invoke();
    }
}
