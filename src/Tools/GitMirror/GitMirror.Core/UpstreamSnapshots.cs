namespace GitMirror.Core;

/// <summary>
/// 刚读过的上游状态（按「缓存目录 + 上游地址」记，只存在内存里）。
/// 预览、更新日志这类只读任务在短时间内沿用，不必每次都连 GitHub；真正同步不沿用，每次都读最新的。
/// 状态只是"上游有哪些引用"，对象在本机缓存里：缓存被清掉时必须一并作废（<see cref="GitMirrorSiteStore.ClearCache"/> 会调 <see cref="Clear"/>）。
/// </summary>
public static class UpstreamSnapshots
{
    /// <summary>多久之内的上游状态可以沿用。</summary>
    public static TimeSpan MaxAge { get; set; } = TimeSpan.FromMinutes(2);

    private static readonly object _sync = new();
    private static readonly Dictionary<string, (DateTime Time, Dictionary<string, string> Refs)> _items = new(StringComparer.Ordinal);

    /// <summary>取最近一次读到的上游状态；没有或已过期时返回 false。</summary>
    public static bool TryGet(string key, out Dictionary<string, string> refs, out int ageSeconds)
    {
        lock (_sync)
        {
            refs = [];
            ageSeconds = 0;
            if (!_items.TryGetValue(key, out var item)) return false;
            var age = DateTime.Now - item.Time;
            if (age > MaxAge)
            {
                _items.Remove(key);
                return false;
            }
            refs = item.Refs;
            ageSeconds = (int)age.TotalSeconds;
            return true;
        }
    }

    /// <summary>记下刚读到的上游状态（字典此后只读）。</summary>
    public static void Set(string key, Dictionary<string, string> refs)
    {
        lock (_sync)
        {
            _items[key] = (DateTime.Now, refs);
            foreach (var stale in _items.Where(kv => DateTime.Now - kv.Value.Time > MaxAge).Select(kv => kv.Key).ToList())
                _items.Remove(stale);
        }
    }

    /// <summary>作废某一项（推送改变了 GitLab 的现状之后：缓存里比对用的 GitLab 状态已经不代表现在了）。</summary>
    public static void Invalidate(string key)
    {
        lock (_sync) _items.Remove(key);
    }

    /// <summary>全部作废（本机缓存被清掉时调用：光有引用清单、没有对象，没法比对）。</summary>
    public static void Clear()
    {
        lock (_sync) _items.Clear();
    }
}
