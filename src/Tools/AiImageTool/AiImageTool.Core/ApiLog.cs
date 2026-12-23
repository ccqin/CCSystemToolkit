using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiImageTool.Core;

public sealed record ApiCall(DateTime Started, string Operation, string Endpoint, string Model, string Parameters,
    int? HttpStatus, long Milliseconds, bool Success, string Summary, string RequestId)
{
    public string Time => Started.ToString("HH:mm:ss");
    public string Brief => Summary.Split('\n')[0];
    public string Result => $"{(Success ? "成功" : "失败")} {HttpStatus}";
    public string Duration => $"{Milliseconds:N0} ms";
    public string Details => $"{Started:yyyy-MM-dd HH:mm:ss}  {Operation}  {Duration}\n{Endpoint}\n" +
        (Model.Length == 0 ? "" : $"模型：{Model}\n{Parameters}\n") +
        (RequestId.Length == 0 ? "" : $"Request ID：{RequestId}\n") + Summary;
}

// 仅保留当前进程中的诊断信息，不把供应商返回的内容写入统一日志或作品库。
public static class ApiLog
{
    private static readonly List<ApiCall> Calls = [];
    public static event Action? Changed;
    public static ApiCall[] Snapshot() { lock (Calls) return Calls.ToArray(); }
    public static void Clear() { lock (Calls) Calls.Clear(); Changed?.Invoke(); }
    internal static void Add(ApiCall call)
    {
        lock (Calls)
        {
            Calls.Insert(0, call);
            if (Calls.Count > 200) Calls.RemoveAt(200);
        }
        Changed?.Invoke();
    }

    // 只摘取错误字段，跳过 input、请求头、图片数据和服务端回显的请求对象。
    internal static string ErrorBody(string body, string key, string prompt)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        if (body.TrimStart().StartsWith('<')) return "收到 HTML/XML 页面，请检查 API 地址或网关。";
        if (body.Length > 65536) return "错误响应过大，未显示正文。";
        List<string> lines = [];
        void Read(JsonElement item, string field)
        {
            if (lines.Count >= 24) return;
            switch (item.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var name in new[] { "error", "message", "detail", "msg", "error_description", "errors", "type", "code", "param", "loc", "request_id", "requestId" })
                        if (item.TryGetProperty(name, out var child)) Read(child, name);
                    break;
                case JsonValueKind.Array:
                    foreach (var child in item.EnumerateArray().Take(12)) Read(child, field);
                    break;
                case JsonValueKind.String or JsonValueKind.Number:
                    lines.Add($"{field}: {item}");
                    break;
            }
        }
        try
        {
            using var doc = JsonDocument.Parse(body);
            Read(doc.RootElement, "error");
        }
        catch (JsonException)
        {
            if (!body.TrimStart().StartsWith('{') && !body.TrimStart().StartsWith('[')) lines.Add(body.Trim());
        }
        return Clean(string.Join('\n', lines), key, prompt);
    }

    internal static string Clean(string text, string key, string prompt)
    {
        if (key.Length != 0) text = text.Replace(key, "[密钥已隐藏]", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(prompt)) text = text.Replace(prompt, "[提示词已隐藏]", StringComparison.Ordinal);
        text = Regex.Replace(text, @"(?i)https?://[^\s]+|\bBearer\s+[^\s,]+|\bsk-[\w.-]+|[a-zA-Z0-9+/=_-]{128,}", "[已隐藏]");
        text = Regex.Replace(text, "(?i)(api[_-]?key|authorization|token|password|prompt)[\\s\"']*[:=][^\\r\\n]*", "$1: [已隐藏]");
        return text.Length > 4096 ? text[..4096] + "…（已截断）" : text;
    }
}
