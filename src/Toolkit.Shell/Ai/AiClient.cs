using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Toolkit.Shell.Ai;

/// <summary>OpenAI 兼容对话 API 客户端（非流式）。不跟随重定向、不保存站点密钥到 HttpClient 默认头。</summary>
public static class AiClient
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    public static Uri NormalizeBaseUrl(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !(uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && uri.IsLoopback))
            throw new InvalidOperationException("请填写 HTTPS API Base URL，不含用户名、密码、查询或片段（本机回环地址可用 HTTP）。");
        var path = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/models" })
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { path = path[..^suffix.Length]; break; }
        if (!path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) path += "/v1";
        return new Uri(path + "/", UriKind.Absolute);
    }

    public static async Task<IReadOnlyList<string>> ListModelsAsync(AiProfile profile, CancellationToken cancellationToken = default)
    {
        var (json, _, elapsed, endpoint) = await SendAsync(profile, "models", null, cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("OpenAI 兼容接口没有返回 models data 数组。");
        var models = data.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out _))
            .Select(item => item.GetProperty("id").GetString() ?? "").Where(id => id.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        AiCallLog.Add(new(DateTime.Now, "获取模型", endpoint, profile.Model, 200, elapsed, true, $"HTTP 200 · 返回 {models.Length} 个模型"));
        return models;
    }

    /// <summary>
    /// 非流式或流式（SSE）对话。默认流式：网关（Cloudflare / 1Panel 这类）对“迟迟没有字节”的连接会判超时（HTTP 524，短的只有 15 秒），
    /// 推理模型先思考再回答时非流式经常被播；流式时思考增量一直在流动，就不会。服务端不理 stream 直接回整份 JSON 时也能解析。
    /// </summary>
    public static async Task<AiChatResult> ChatAsync(AiProfile profile, string model, string prompt, string? systemPrompt = null,
        CancellationToken cancellationToken = default, bool stream = true)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("请指定模型。", nameof(model));
        if (string.IsNullOrWhiteSpace(prompt)) throw new ArgumentException("提示词不能为空。", nameof(prompt));
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(systemPrompt)) messages.Add(new { role = "system", content = systemPrompt });
        messages.Add(new { role = "user", content = prompt });
        var endpoint = new Uri(NormalizeBaseUrl(profile.BaseUrl), "chat/completions");
        var started = Stopwatch.StartNew();
        (string Text, int Status, long? PromptTokens, long? CompletionTokens, bool Sse) outcome;
        if (!stream)
            outcome = await SendJsonAsync(profile, endpoint, BuildChatBody(model, messages, stream, includeUsage: false), cancellationToken, model, prompt, started).ConfigureAwait(false);
        else
        {
            // 流式默认带 stream_options.include_usage（OpenAI 系要它才在收尾块里给 usage）；个别服务端不认这个字段回 400，去掉重试一次并记住
            while (true)
            {
                // 用本次请求自己的 include 判断（并行请求里别的一个可能已经把全局标记关掉，本请求照样得重试）
                var include = Volatile.Read(ref _includeUsage) != 0;
                try
                {
                    outcome = await SendStreamAsync(profile, endpoint, BuildChatBody(model, messages, stream, include), cancellationToken, model, prompt, started).ConfigureAwait(false);
                    break;
                }
                catch (InvalidOperationException ex) when (include && IsStreamOptionsRejected(ex))
                {
                    Volatile.Write(ref _includeUsage, 0);
                }
            }
        }
        var (text, status, promptTokens, completionTokens, sse) = outcome;
        var result = new AiChatResult(text, model, promptTokens, completionTokens, started.ElapsedMilliseconds);
        AiCallLog.Add(new(DateTime.Now, "对话", endpoint.ToString(), model, status, started.ElapsedMilliseconds, true,
            $"HTTP {status}{(sse ? " 流式" : "")} · {text.Length} 字 · {promptTokens?.ToString() ?? "未知"} 输入 / {completionTokens?.ToString() ?? "未知"} 输出 token"));
        return result;
    }

    private static int _includeUsage = 1;

    private static string BuildChatBody(string model, List<object> messages, bool stream, bool includeUsage)
    {
        var payload = new Dictionary<string, object> { ["model"] = model, ["messages"] = messages, ["stream"] = stream };
        if (includeUsage) payload["stream_options"] = new { include_usage = true };
        return JsonSerializer.Serialize(payload);
    }

    /// <summary>400 且错误里点名 stream_options（或“未知参数 / 多余字段”类措辞）才算不认这个参数；401 / 429 、“未知模型”这些不算。</summary>
    private static bool IsStreamOptionsRejected(Exception ex)
    {
        var message = ex.Message;
        if (!message.Contains("HTTP 400", StringComparison.Ordinal)) return false;
        if (message.Contains("stream_options", StringComparison.OrdinalIgnoreCase) || message.Contains("include_usage", StringComparison.OrdinalIgnoreCase)) return true;
        var unknown = new[] { "unknown", "unrecognized", "extra", "not permitted", "不允许", "未知", "多余" }.Any(word => message.Contains(word, StringComparison.OrdinalIgnoreCase));
        var parameter = new[] { "parameter", "field", "argument", "property", "参数", "字段" }.Any(word => message.Contains(word, StringComparison.OrdinalIgnoreCase));
        return unknown && parameter;
    }

    private static long? Number(JsonElement root, string parent, string property) =>
        root.TryGetProperty(parent, out var p) && p.TryGetProperty(property, out var n) && n.TryGetInt64(out var value) ? value : null;

    /// <summary>整份 JSON 响应（模型列表 / 非流式对话）。</summary>
    private static async Task<(string Json, int Status, long Milliseconds, string Endpoint)> SendAsync(AiProfile profile, string path, string? body,
        CancellationToken cancellationToken, string? model = null, string sensitiveText = "")
    {
        var endpoint = new Uri(NormalizeBaseUrl(profile.BaseUrl), path);
        var started = Stopwatch.StartNew();
        var (json, status, _, _) = await SendCoreAsync(profile, endpoint, body, cancellationToken, model, sensitiveText, started,
            async (response, ct) =>
            {
                var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (json.Length == 0) throw new InvalidDataException("API 返回了空响应。");
                return (json, (long?)null, (long?)null);
            }).ConfigureAwait(false);
        return (json, status, started.ElapsedMilliseconds, endpoint.ToString());
    }

    /// <summary>非流式对话：复用 SendCoreAsync，解析 message.content 与 usage。</summary>
    private static async Task<(string Text, int Status, long? PromptTokens, long? CompletionTokens, bool Sse)> SendJsonAsync(AiProfile profile, Uri endpoint, string body,
        CancellationToken cancellationToken, string model, string prompt, Stopwatch started)
    {
        var (json, status, _, _) = await SendCoreAsync(profile, endpoint, body, cancellationToken, model, prompt, started,
            async (response, ct) =>
            {
                var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (json.Length == 0) throw new InvalidDataException("API 返回了空响应。");
                return (json, (long?)null, (long?)null);
            }).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new InvalidDataException("对话接口没有返回 choices。");
        var message = choices[0].TryGetProperty("message", out var m) ? m : default;
        var text = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
            ? content.GetString() ?? "" : "";
        if (text.Length == 0) throw new InvalidDataException("对话接口返回的 message.content 为空或不是文本。");
        return (text, status, Number(doc.RootElement, "usage", "prompt_tokens"), Number(doc.RootElement, "usage", "completion_tokens"), false);
    }

    /// <summary>流式对话：只收响应头就开始逐行读 SSE，拼接 delta.content（思考增量 reasoning_content 不进正文）；服务端回的是整份 JSON 时按非流式解析。</summary>
    private static async Task<(string Text, int Status, long? PromptTokens, long? CompletionTokens, bool Sse)> SendStreamAsync(AiProfile profile, Uri endpoint, string body,
        CancellationToken cancellationToken, string model, string prompt, Stopwatch started)
    {
        var mediaType = "";
        var (text, status, promptTokens, completionTokens) = await SendCoreAsync(profile, endpoint, body, cancellationToken, model, prompt, started,
            async (response, ct) =>
            {
                mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (!mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    // 服务端不支持 stream、直接回了整份 JSON
                    var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (json.Length == 0) throw new InvalidDataException("API 返回了空响应。");
                    using var doc = JsonDocument.Parse(json);
                    var message = doc.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 && choices[0].TryGetProperty("message", out var m) ? m : default;
                    var text = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var contentNode) && contentNode.ValueKind == JsonValueKind.String ? contentNode.GetString() ?? "" : "";
                    return (text, Number(doc.RootElement, "usage", "prompt_tokens"), Number(doc.RootElement, "usage", "completion_tokens"));
                }
                await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var content = new StringBuilder();
                long? promptTokens = null, completionTokens = null;
                var data = new StringBuilder();
                string? line;
                while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                {
                    if (line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        var piece = line[5..].TrimStart();
                        if (piece == "[DONE]") break;
                        // 绝大多数服务端一行 data 就是一个完整 JSON，直接处理；不是完整 JSON（跨多行的 data）才攒到空行再解析
                        if (TryApply(piece)) continue;
                        if (data.Length > 0) data.Append('\n');
                        data.Append(piece);
                    }
                    else if (line.Length == 0 && data.Length > 0) { TryApply(data.ToString()); data.Clear(); }
                    // event: / id: / retry: / 以 : 开头的注释（keep-alive）都忽略
                }
                if (data.Length > 0) TryApply(data.ToString());
                if (content.Length == 0) throw new InvalidDataException("流式响应结束但没有收到任何正文增量。");
                return (content.ToString(), promptTokens, completionTokens);

                // 处理一个事件的 payload：累计 delta.content（思考增量 reasoning_content 不进正文），顺手记 usage、识别错误事件
                bool TryApply(string payload)
                {
                    if (payload.Length == 0) return true;
                    try
                    {
                        using var doc = JsonDocument.Parse(payload);
                        var root = doc.RootElement;
                        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out _))
                            throw new InvalidDataException("AI 服务在流式响应中报错：" + root.GetProperty("error").ToString());
                        if (root.TryGetProperty("usage", out var usage))
                        {
                            if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.TryGetInt64(out var p)) promptTokens = p;
                            if (usage.TryGetProperty("completion_tokens", out var ct2) && ct2.TryGetInt64(out var c)) completionTokens = c;
                        }
                        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 &&
                            choices[0].TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object &&
                            delta.TryGetProperty("content", out var pieceText) && pieceText.ValueKind == JsonValueKind.String)
                            content.Append(pieceText.GetString());
                        return true;
                    }
                    catch (JsonException) { return false; }
                }
            }).ConfigureAwait(false);
        return (text, status, promptTokens, completionTokens, mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>发请求 + 统一的错误说明与调用日志；响应由 <paramref name="read"/> 读取（返回正文与可选的 token 用量）。</summary>
    private static async Task<(string Text, int Status, long? PromptTokens, long? CompletionTokens)> SendCoreAsync(AiProfile profile, Uri endpoint, string? body,
        CancellationToken cancellationToken, string? model, string sensitiveText, Stopwatch started,
        Func<HttpResponseMessage, CancellationToken, Task<(string Text, long? PromptTokens, long? CompletionTokens)>> read)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(profile.TimeoutSeconds, 10, 1800)));
        string apiKey = "";
        int? status = null;
        var path = endpoint.PathAndQuery;
        try
        {
            apiKey = profile.ReadApiKey();
            if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("请先填写 API Key。");
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                var detail = await SafeErrorDetail(response, apiKey, sensitiveText, timeout.Token).ConfigureAwait(false);
                throw new InvalidOperationException(ExplainStatus(response.StatusCode, detail, response.Headers.Location));
            }
            var (text, promptTokens, completionTokens) = await read(response, timeout.Token).ConfigureAwait(false);
            return (text, status.Value, promptTokens, completionTokens);
        }
        catch (Exception ex)
        {
            string summary = Explain(ex);
            if (status is { } code && !summary.StartsWith("HTTP ", StringComparison.Ordinal)) summary = $"HTTP {code} · {summary}";
            AiCallLog.Add(new(DateTime.Now, path.EndsWith("models", StringComparison.OrdinalIgnoreCase) ? "获取模型" : "对话", endpoint.ToString(), model ?? profile.Model,
                status, started.ElapsedMilliseconds, false, Clean(summary, apiKey, sensitiveText)));
            throw new InvalidOperationException(summary, ex);
        }
    }

    private static async Task<string> SafeErrorDetail(HttpResponseMessage response, string key, string sensitiveText, CancellationToken ct)
    {
        string raw;
        try { raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
        catch { return ""; }
        if (raw.Length > 16_384) raw = raw[..16_384];
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                var value = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message)
                    ? message.ToString() : error.ToString();
                return Clean(value, key, sensitiveText);
            }
        }
        catch (JsonException) { }
        return "";
    }

    private static string ExplainStatus(HttpStatusCode status, string detail, Uri? redirect)
    {
        int code = (int)status;
        string reason = code switch
        {
            401 => "请核对 API Key 是否有效。", 403 => "权限不足或被服务端网关拦截。", 404 => "请核对 Base URL 与接口路径。",
            402 => "请检查 API 账户余额。", 429 => "请求过于频繁或额度不足。", >= 500 => "AI 服务或网关异常。",
            >= 300 and < 400 => "API 发生重定向，请填写最终 API 地址。", _ => "API 请求失败，请检查配置。"
        };
        var redirectText = redirect is null ? "" : $" 重定向目标：{redirect.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.SafeUnescaped)}";
        return $"HTTP {code} · {(detail.Length == 0 ? reason : detail)}{redirectText}";
    }

    public static string Explain(Exception ex) => ex switch
    {
        OperationCanceledException => "请求已取消或超时。", HttpRequestException => "网络请求失败，请检查地址、网络与代理。",
        CryptographicException => "API Key 解密失败，请重新配置。",
        InvalidDataException => ex.Message, InvalidOperationException => ex.Message,
        _ => ex.Message.Length == 0 ? "AI API 调用失败。" : ex.Message
    };

    private static string Clean(string value, string key, string sensitiveText = "")
    {
        if (key.Length > 0) value = value.Replace(key, "***", StringComparison.Ordinal);
        if (sensitiveText.Length > 0) value = value.Replace(sensitiveText, "[提示词已隐藏]", StringComparison.Ordinal);
        return value;
    }
}
