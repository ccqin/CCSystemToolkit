using System.Security.Cryptography;
using System.Text;

namespace Toolkit.Shell.Ai;

/// <summary>一个 OpenAI 兼容的对话 API 档案。API Key 仅以当前 Windows 用户 DPAPI 密文持久化。</summary>
public sealed record AiProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "新 API";
    public string BaseUrl { get; init; } = "";
    public string Model { get; init; } = "";
    public string ProtectedApiKey { get; init; } = "";
    public int TimeoutSeconds { get; init; } = 120;

    /// <summary>新建 / 更新档案时由 UI 调用。空密钥不允许保存；密钥不会进入数据库或普通日志。</summary>
    public AiProfile WithApiKey(string apiKey)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("AI API 密钥加密需要 Windows DPAPI。");
        if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("请填写 API Key。");
        var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(apiKey.Trim()), null, DataProtectionScope.CurrentUser);
        return this with { ProtectedApiKey = Convert.ToBase64String(cipher) };
    }

    /// <summary>只在发请求时解密；解密失败时提示用户在当前 Windows 账户下重新配置。</summary>
    public string ReadApiKey()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("AI API 密钥解密需要 Windows DPAPI。");
        if (string.IsNullOrWhiteSpace(ProtectedApiKey)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedApiKey), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        { throw new InvalidOperationException("API Key 解密失败，请在创建它的 Windows 账户下重新填写密钥。", ex); }
    }
}

/// <summary>纯内存调用结果；只含公开响应摘要，不含 API Key。</summary>
public sealed record AiChatResult(string Text, string Model, long? PromptTokens, long? CompletionTokens, long Milliseconds);

/// <summary>调用日志条目；请求提示词不保存，密钥不会出现在任何字段。</summary>
public sealed record AiCallLogEntry(DateTime StartedAt, string Operation, string Endpoint, string Model,
    int? StatusCode, long Milliseconds, bool Success, string Summary);

/// <summary>调用日志异常：尚未配置默认 AI API。UI 可用它显示「去配置」入口。</summary>
public sealed class AiNotConfiguredException() : InvalidOperationException("尚未配置默认 AI API。请先到「设置 → AI API」添加档案并设为默认。 ");
