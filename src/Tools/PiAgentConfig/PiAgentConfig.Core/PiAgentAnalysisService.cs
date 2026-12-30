using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Toolkit.Shell.Ai;

namespace PiAgentConfig.Core;

/// <summary>AI 对一个角色的分析结果。只用于展示与建议，不会自动写进 Pi 配置。</summary>
public sealed record PiAgentAnalysis(string Name, string Purpose, bool? NeedsThinking, string? SuggestedThinking, string Reason)
{
    /// <summary>表格里「AI 建议」列的第一行。</summary>
    public string Headline =>
        SuggestedThinking is null ? NeedsThinking == false ? "不需要思考深度" : "未给出建议"
        : "建议：" + SuggestedThinking;
}

/// <summary>一次批量分析的结果：成功的角色 + 失败分组的说明（一组失败不影响其它组的结果）。</summary>
public sealed record PiAgentAnalysisReport(IReadOnlyList<PiAgentAnalysis> Results, IReadOnlyList<string> Errors, int Chunks)
{
    public bool Complete => Errors.Count == 0;
    public int FailedChunks => Errors.Count;
}

/// <summary>
/// 把子代理定义清单交给全局默认 AI（设置 → AI API），拿回每个角色的职责、是否需要思考深度和建议值。
/// 只发送 frontmatter 摘要（名称 / 描述 / thinking / tools / acceptanceRole / runner），不发送正文提示词，不含任何凭据。
///
/// 为什么要分组：网关（如 Cloudflare）对非流式请求有约 100 秒的无响应上限，13 个角色一份 JSON 让推理模型一次生成，
/// 经常超过这个时间被掐成 HTTP 524。按 3 个角色一组、最多 3 组并行，每组输出短、几十秒内返回；瞬时错误（429 / 5xx / 超时）自动重试一次。
/// </summary>
public sealed class PiAgentAnalysisService
{
    /// <summary>Pi 认可的 thinking 取值（与界面下拉一致）；false / off 视为关闭。</summary>
    public static readonly IReadOnlyList<string> ThinkingLevels = ["off", "minimal", "low", "medium", "high", "xhigh", "max"];

    public int ChunkSize { get; init; } = 3;
    public int MaxParallel { get; init; } = 3;

    private const string SystemPrompt = "你是 AI 编码代理的配置助手。只输出要求的 JSON 数组，不要 Markdown 代码块、不要前后解释文字、不要输出思考过程。";

    public int ChunkCount(int agents) => agents <= 0 ? 0 : (int)Math.Ceiling(agents / (double)ChunkSize);

    public string BuildPrompt(IReadOnlyList<PiAgentDescriptor> agents)
    {
        var text = new StringBuilder();
        text.AppendLine("下面是 Pi 编码代理里的子代理（subagent）定义清单（只含 YAML frontmatter 摘要）。请为每一个角色：");
        text.AppendLine("1) 用一句中文说明它是做什么的（不超过 30 字）；");
        text.AppendLine("2) 判断它是否需要“思考深度”（thinking level）：探索 / 检索 / 格式转换 / 轻量委派类通常不需要，审查 / 架构决策 / 复杂实现 / 证据核查类通常需要；");
        text.AppendLine("3) 给出建议的 thinking 值，只能从这几个里选一个：off, minimal, low, medium, high, xhigh, max；不需要思考的给 off 或 minimal；定义里已声明 thinking 的，除非明显不合理，否则尊重声明值；外部 CLI 代理（runner 为 external-cli）的模型与思考深度不由 Pi 控制，suggestedThinking 填 null、needsThinking 填 null；");
        text.AppendLine("4) 用一句中文说明理由（不超过 40 字，指出依据，不要泛泛而谈）。");
        text.AppendLine();
        text.AppendLine("只输出 JSON 数组，每个元素格式如下（name 必须与下面的名字完全一致，顺序保持一致）：");
        text.AppendLine("{\"name\": \"<角色名>\", \"purpose\": \"<中文一句话>\", \"needsThinking\": true, \"suggestedThinking\": \"high\", \"reason\": \"<中文理由>\"}");
        text.AppendLine();
        text.AppendLine("角色清单：");
        foreach (var agent in agents) text.AppendLine(agent.ToAnalysisText());
        return text.ToString();
    }

    /// <summary>分组并行分析；<paramref name="progress"/> 每完成一组报一次（已完成组数）。一组失败不抛，记在 <see cref="PiAgentAnalysisReport.Errors"/> 里。</summary>
    public async Task<PiAgentAnalysisReport> AnalyzeAsync(IReadOnlyList<PiAgentDescriptor> agents, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (agents.Count == 0) return new PiAgentAnalysisReport([], [], 0);
        // 没默认档案就别起任务：直接把「未配置」抛给界面（分组里的异常会被当成某一组失败，不能让它混进去）
        if (AiProfileStore.Default is null) throw new AiNotConfiguredException();
        var chunks = agents.Chunk(ChunkSize).ToArray();
        var results = new List<PiAgentAnalysis>[chunks.Length];
        var errors = new string?[chunks.Length];
        var done = 0;
        using var gate = new SemaphoreSlim(Math.Max(1, MaxParallel));
        var tasks = new List<Task>();
        foreach (var (chunk, index) in chunks.Select((chunk, index) => (chunk, index)))
        {
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try { results[index] = [.. await AnalyzeChunkWithRetryAsync(chunk, cancellationToken).ConfigureAwait(false)]; }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (AiNotConfiguredException) { throw; }
                catch (Exception ex) { errors[index] = $"[{string.Join(", ", chunk.Select(a => a.Name))}] {AiClient.Explain(ex)}"; }
                finally
                {
                    gate.Release();
                    Interlocked.Increment(ref done);
                    progress?.Report(done);
                }
            }, cancellationToken));
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return new PiAgentAnalysisReport(results.Where(list => list is not null).SelectMany(list => list).ToArray(), errors.Where(e => e is not null).Select(e => e!).ToArray(), chunks.Length);
    }

    private async Task<IReadOnlyList<PiAgentAnalysis>> AnalyzeChunkWithRetryAsync(PiAgentDescriptor[] chunk, CancellationToken cancellationToken)
    {
        try { return await AnalyzeChunkAsync(chunk, cancellationToken).ConfigureAwait(false); }
        catch (AiNotConfiguredException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception first) when (IsTransient(first))
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            return await AnalyzeChunkAsync(chunk, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<PiAgentAnalysis>> AnalyzeChunkAsync(PiAgentDescriptor[] chunk, CancellationToken cancellationToken)
    {
        var result = await AiChat.AskAsync(BuildPrompt(chunk), SystemPrompt, cancellationToken).ConfigureAwait(false);
        return Parse(result.Text, chunk);
    }

    /// <summary>429 / 5xx / 超时这类瞬时错误值得重试一次；401、400 这种重试也一样失败。</summary>
    private static bool IsTransient(Exception ex)
    {
        if (ex is HttpRequestException or TaskCanceledException) return true;
        var message = ex.Message;
        return message.Contains("HTTP 429", StringComparison.Ordinal) || message.Contains("HTTP 5", StringComparison.Ordinal) ||
               message.Contains("超时", StringComparison.Ordinal) || message.Contains("timeout", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>宽容解析：允许代码块围栏、前后杂文、顶层是 {"agents": [...]} 这类包裹；认不出的条目跳过，名字对不上的丢弃。</summary>
    public static IReadOnlyList<PiAgentAnalysis> Parse(string text, IReadOnlyList<PiAgentDescriptor> agents)
    {
        var known = agents.Select(agent => agent.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var element = ExtractJson(text);
        JsonElement[] items = element is null ? [] : Enumerate(element.Value).ToArray();
        var list = new List<PiAgentAnalysis>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            // 元素可能是 {"name":...}，也可能被包成 {"agent": {...}} / {"result": {...}}
            var obj = item.TryGetProperty("name", out _) ? item
                : new[] { "agent", "result", "role", "item" }.Where(key => item.TryGetProperty(key, out _)).Select(key => item.GetProperty(key)).FirstOrDefault(nested => nested.ValueKind == JsonValueKind.Object);
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("name", out var nameNode)) continue;
            var name = nameNode.ToString().Trim();
            if (!known.Contains(name) || !seen.Add(name)) continue;
            string? suggested = null;
            if (obj.TryGetProperty("suggestedThinking", out var thinkingNode) && thinkingNode.ValueKind == JsonValueKind.String)
            {
                var candidate = thinkingNode.GetString()?.Trim().ToLowerInvariant();
                if (candidate is "false" or "none" or "no" or "not needed") candidate = "off";
                if (candidate is not null && ThinkingLevels.Contains(candidate)) suggested = candidate;
            }
            bool? needs = null;
            if (obj.TryGetProperty("needsThinking", out var needsNode))
            {
                if (needsNode.ValueKind == JsonValueKind.True) needs = true;
                else if (needsNode.ValueKind == JsonValueKind.False) needs = false;
                else if (needsNode.ValueKind == JsonValueKind.String && bool.TryParse(needsNode.GetString(), out var parsed)) needs = parsed;
            }
            string String(string key) => obj.TryGetProperty(key, out var node) && node.ValueKind == JsonValueKind.String ? node.GetString()!.Trim() : "";
            list.Add(new PiAgentAnalysis(name, String("purpose"), needs, suggested, String("reason")));
        }
        return list;
    }

    private static JsonElement? ExtractJson(string text)
    {
        var cleaned = Regex.Replace(text, "```(?:json)?", "", RegexOptions.IgnoreCase).Trim();
        foreach (var candidate in new[] { cleaned, Slice(cleaned, '['), Slice(cleaned, '{') })
        {
            if (candidate is null) continue;
            try
            {
                using var doc = JsonDocument.Parse(candidate);
                if (doc.RootElement.ValueKind is JsonValueKind.Array or JsonValueKind.Object) return doc.RootElement.Clone();
            }
            catch (JsonException) { }
        }
        return null;
    }

    private static string? Slice(string text, char open)
    {
        var start = text.IndexOf(open);
        if (start < 0) return null;
        var close = open == '[' ? ']' : '}';
        var end = text.LastIndexOf(close);
        return end > start ? text[start..(end + 1)] : null;
    }

    private static IEnumerable<JsonElement> Enumerate(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray();
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "agents", "roles", "results", "items", "data", "analysis" })
                if (element.TryGetProperty(key, out var nested) && nested.ValueKind == JsonValueKind.Array) return nested.EnumerateArray();
        }
        return [];
    }
}
