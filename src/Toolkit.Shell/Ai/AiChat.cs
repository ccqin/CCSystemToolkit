namespace Toolkit.Shell.Ai;

/// <summary>进程内最近 200 次 AI API 调用摘要。提示词与 API Key 不记录。</summary>
public static class AiCallLog
{
    private const int Limit = 200;
    private static readonly object Sync = new();
    private static readonly LinkedList<AiCallLogEntry> Entries = [];
    public static event Action? Changed;
    public static IReadOnlyList<AiCallLogEntry> Recent
    {
        get { lock (Sync) return Entries.ToArray(); }
    }

    public static void Add(AiCallLogEntry entry)
    {
        lock (Sync)
        {
            Entries.AddFirst(entry);
            while (Entries.Count > Limit) Entries.RemoveLast();
        }
        Changed?.Invoke();
    }

    public static void Clear()
    {
        lock (Sync) Entries.Clear();
        Changed?.Invoke();
    }
}

/// <summary>工具卡片调用 AI 的稳定入口：默认档案 + 默认模型。提示词由调用方负责提供脱敏内容。</summary>
public static class AiChat
{
    /// <summary>对话并返回文本。非流式，所有工具共享同一份全局默认档案。</summary>
    public static async Task<AiChatResult> AskAsync(string prompt, string? systemPrompt = null,
        CancellationToken cancellationToken = default)
    {
        var profile = AiProfileStore.Default ?? throw new AiNotConfiguredException();
        if (string.IsNullOrWhiteSpace(profile.Model)) throw new AiNotConfiguredException();
        return await AiClient.ChatAsync(profile, profile.Model, prompt, systemPrompt, cancellationToken).ConfigureAwait(false);
    }
}
