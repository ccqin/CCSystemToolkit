using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AiImageTool.Core;

public sealed record Site(Guid Id, string Name, string Address, string Cipher, int Timeout,
    string[] Catalog, string[] Enabled, string Default, string[] Manual)
{
    public static readonly string[] Recommended = ["gpt-image-2.6-flare", "gpt-image-2.6-sunburst"];
    public static Site New() => new(Guid.NewGuid(), "新站点", "", "", 300, [], Recommended, Recommended[0], Recommended);
    public override string ToString() => Name;
    public static bool LooksLikeImage(string id) => new[] { "image", "dall-e", "flux", "stable-diffusion", "imagen", "midjourney", "seedream" }
        .Any(s => id.Contains(s, StringComparison.OrdinalIgnoreCase));

    public static string Protect(string key)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("请填写 API Key。");
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser));
    }

    public string ReadKey()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return Cipher.Length == 0 ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Cipher), null, DataProtectionScope.CurrentUser));
    }
}

public sealed record Options(string Model, string Size = "", string Quality = "", string Format = "", string Background = "", int Count = 1,
    string AspectRatio = "1:1", string Resolution = "自动");
public sealed record Discovery(string[] Models, int Status, long Milliseconds);

public static class ImageApi
{
    // 不跟随重定向，不在 HttpClient.DefaultRequestHeaders 上保存站点令牌。
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 128 * 1024 * 1024 };

    public static string Normalize(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var u) || u.UserInfo != "" || u.Query != "" || u.Fragment != "" ||
            !(u.Scheme == "https" || u.Scheme == "http" && u.IsLoopback))
            throw new InvalidOperationException("请填写 HTTPS 站点地址，不含凭据、查询或片段（本机可用 HTTP）。");
        var root = u.GetLeftPart(UriPartial.Path).TrimEnd('/');
        foreach (var suffix in new[] { "/images/generations", "/images/edits", "/models" })
            if (root.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { root = root[..^suffix.Length]; break; }
        return root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? root : root + "/v1";
    }

    private static async Task<T> Send<T>(Site site, string path, HttpContent? content, CancellationToken ct,
        Func<JsonDocument, int, Task<T>> parse, Func<T, string> describe, Options? options = null, string prompt = "", int refs = 0)
    {
        var started = DateTime.Now;
        var watch = Stopwatch.StartNew();
        var method = content == null ? HttpMethod.Get : HttpMethod.Post;
        var endpoint = Normalize(site.Address) + path;
        using var request = new HttpRequestMessage(method, endpoint) { Content = content };
        string key = site.ReadKey();
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("请填写 API Key。");
        string requestId = "", summary = "";
        int? status = null;
        bool success = false;
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            status = (int)response.StatusCode;
            if (response.Headers.TryGetValues("x-request-id", out var ids)) requestId = ApiLog.Clean(ids.FirstOrDefault() ?? "", key, prompt);
            using var doc = await ReadResponse(response, key, prompt, ct).ConfigureAwait(false);
            var result = await parse(doc, status.Value).ConfigureAwait(false);
            summary = $"HTTP {status} · {describe(result)}";
            success = true;
            return result;
        }
        catch (Exception ex)
        {
            summary = ex is OperationCanceledException ? "请求已取消或超时。" : Explain(ex);
            if (status != null && !summary.StartsWith("HTTP ")) summary = $"HTTP {status} · {summary}";
            throw;
        }
        finally
        {
            var operation = options == null ? "获取模型" : refs == 0 ? "文生图" : "改图";
            string parameters = options == null ? "" : $"{content?.Headers.ContentType?.MediaType} · 参考图 {refs} 张 · " +
                string.Join(" · ", Fields(options).Where(p => p.Key != "model").Select(p => $"{p.Key}={p.Value}").DefaultIfEmpty("其余参数使用默认值"));
            ApiLog.Add(new(started, operation, $"{method} {endpoint.Replace(key, "***", StringComparison.Ordinal)}",
                ApiLog.Clean(options?.Model ?? "", key, ""), ApiLog.Clean(parameters, key, ""), status, watch.ElapsedMilliseconds,
                success, summary, requestId));
        }
    }

    private static async Task<JsonDocument> ReadResponse(HttpResponseMessage response, string key, string prompt, CancellationToken ct)
    {
        int status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
        {
            var reason = status switch
            {
                401 => "请核对 API Key 是否有效。",
                403 => "权限不足或被网关拦截。",
                404 => "请核对接口路径，站点可能不支持此接口。",
                429 => "请求过于频繁或额度不足。",
                402 => "请检查站点余额。",
                400 or 422 => "请求被拒绝，服务端没有提供可识别的错误详情。",
                >= 500 => "服务端或网关异常。",
                >= 300 and < 400 => "站点发生重定向，请填写最终 API 地址。",
                _ => "请求失败，请检查接口配置。"
            };
            var detail = ApiLog.ErrorBody(await response.Content.ReadAsStringAsync(ct), key, prompt);
            throw new InvalidOperationException($"HTTP {status} · {(detail.Length == 0 ? reason : detail)}");
        }
        try
        {
            var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            if (doc.RootElement.ValueKind == JsonValueKind.Object && (!doc.RootElement.TryGetProperty("error", out var error) || error.ValueKind == JsonValueKind.Null)) return doc;
            doc.Dispose();
            var detail = ApiLog.ErrorBody(await response.Content.ReadAsStringAsync(ct), key, prompt);
            throw new InvalidDataException(detail.Length == 0 ? "接口返回错误或不兼容的数据。" : detail);
        }
        catch (JsonException) { throw new InvalidDataException("未收到有效 JSON，请检查是否填写了网页地址或被网关拦截。"); }
    }

    public static async Task<Discovery> Discover(Site site, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(30, site.Timeout)));
        return await Send(site, "/models", null, timeout.Token, (doc, status) =>
        {
            var models = Data(doc).EnumerateArray().Select(x => Text(x, "id").Trim()).Where(x => x.Length > 0).Distinct().ToArray();
            if (models.Length == 0 && Data(doc).GetArrayLength() != 0) throw new InvalidDataException("模型列表缺少 id。");
            return Task.FromResult(new Discovery(models, status, watch.ElapsedMilliseconds));
        }, result => $"返回 {result.Models.Length} 个模型").ConfigureAwait(false);
    }

    private static JsonElement Data(JsonDocument doc) => doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
        ? data : throw new InvalidDataException("未找到 OpenAI 兼容的 data 数组。");
    private static string Text(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static Dictionary<string, object> Fields(Options o)
    {
        var fields = new Dictionary<string, object> { ["model"] = o.Model };
        if (o.Count > 1) fields["n"] = o.Count;
        if (o.Size != "") fields["size"] = o.Size;
        if (o.Quality != "") fields["quality"] = o.Quality;
        if (o.Format != "") fields["output_format"] = o.Format;
        if (o.Background != "") fields["background"] = o.Background;
        return fields;
    }

    private static HttpContent Payload(Options o, string prompt, IReadOnlyList<byte[]> images)
    {
        var fields = Fields(o);
        fields["prompt"] = prompt;
        if (images.Count == 0) return JsonContent.Create(fields);
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in fields) form.Add(new StringContent(value.ToString()!), key);
        for (int i = 0; i < images.Count; i++)
        {
            string ext = Extension(images[i]);
            var part = new ByteArrayContent(images[i]);
            part.Headers.ContentType = new MediaTypeHeaderValue("image/" + ext);
            form.Add(part, images.Count == 1 ? "image" : "image[]", $"ref{i}.{ext}");
        }
        return form;
    }

    public static string Extension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "png";
        if (bytes.StartsWith(new byte[] { 255, 216, 255 })) return "jpeg";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return "webp";
        throw new InvalidDataException("图片无效，仅支持 PNG、JPEG 和 WebP。");
    }

    public static async Task<List<byte[]>> Generate(Site site, Options options, string prompt, IReadOnlyList<byte[]> images, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(site.Timeout));
        var token = timeout.Token;
        return await Send(site, images.Count == 0 ? "/images/generations" : "/images/edits", Payload(options, prompt, images), token,
            (doc, _) => ReadImages(doc, options, token), result => $"收到 {result.Count} 张图片", options, prompt, images.Count).ConfigureAwait(false);
    }

    private static async Task<List<byte[]>> ReadImages(JsonDocument doc, Options options, CancellationToken token)
    {
        List<byte[]> output = [];
        foreach (var item in Data(doc).EnumerateArray().Take(options.Count))
        {
            token.ThrowIfCancellationRequested();
            var b64 = Text(item, "b64_json");
            byte[] bytes;
            if (b64.Length != 0) bytes = Convert.FromBase64String(b64);
            else if (Uri.TryCreate(Text(item, "url"), UriKind.Absolute, out var url) && url.Scheme == "https" && url.UserInfo == "")
                bytes = await Client.GetByteArrayAsync(url, token).ConfigureAwait(false);
            else throw new InvalidDataException("结果中没有 b64_json 或 HTTPS 图片地址。");
            Extension(bytes);
            output.Add(bytes);
        }
        return output.Count > 0 ? output : throw new InvalidDataException("接口未返回图片。");
    }

    public static string Explain(Exception e) => e switch
    {
        OperationCanceledException => "请求超时。",
        HttpRequestException h => h.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "无法解析服务器域名。",
            HttpRequestError.SecureConnectionError => "TLS 连接失败，请检查站点证书。",
            _ => "网络请求或图片下载失败，请检查站点、网络及代理。"
        },
        CryptographicException => "密钥解密失败，请在当前 Windows 账户下重新配置。",
        FormatException => "密钥或返回的 Base64 数据格式错误。",
        InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException => e.Message,
        _ => "操作失败，请检查配置和图片格式。"
    };
}
