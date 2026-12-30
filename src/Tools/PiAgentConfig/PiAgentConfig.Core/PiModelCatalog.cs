using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PiAgentConfig.Core;

public sealed record PiModel(string Provider, string Id)
{
    public string Value => $"{Provider}/{Id}";
    public override string ToString() => Value;
}

public class PiModelCatalog
{
    private static readonly Regex ModelLine = new(@"^\s*(\S+)\s+(\S+)\s+\S+", RegexOptions.Compiled);

    public virtual async Task<IReadOnlyList<PiModel>> GetAvailableModelsAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var result = await RunPiAsync(workingDirectory, ["--list-models"], cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException("Pi 无法列出可用模型。请检查 Pi CLI 是否在 PATH 中，以及 provider / 登录凭据是否已配置。 不会读取或显示 API key。");
        return ParseModels(result.Output);
    }

    public virtual async Task RefreshCatalogsAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var result = await RunPiAsync(workingDirectory, ["update", "--models", "--no-approve"], cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException("Pi 刷新模型目录失败。请检查网络和 Pi 中对应 provider 的配置。API key 不会显示在此界面。");
    }

    internal static IReadOnlyList<PiModel> ParseModels(string output)
    {
        var models = new List<PiModel>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = ModelLine.Match(line);
            if (!match.Success || match.Groups[1].Value.Equals("provider", StringComparison.OrdinalIgnoreCase)) continue;
            var model = new PiModel(match.Groups[1].Value, match.Groups[2].Value);
            if (!models.Any(existing => existing.Value.Equals(model.Value, StringComparison.OrdinalIgnoreCase))) models.Add(model);
        }
        if (models.Count == 0) throw new InvalidDataException("没有读取到可用聊天模型。请确认 Pi 已安装并已配置 provider / 登录凭据。");
        return models.OrderBy(model => model.Provider, StringComparer.OrdinalIgnoreCase).ThenBy(model => model.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static async Task<(int ExitCode, string Output)> RunPiAsync(string directory, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, CreateNoWindow = true, WorkingDirectory = directory };
        start.ArgumentList.Add("/d");
        start.ArgumentList.Add("/s");
        start.ArgumentList.Add("/c");
        var command = arguments[0] == "update"
            ? "pi update --models --no-approve"
            : "pi --no-approve --list-models";
        start.ArgumentList.Add(command);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 pi CLI。请确认 Pi CLI 已安装并在 PATH 中。");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var output = await outputTask.ConfigureAwait(false);
        await errorTask.ConfigureAwait(false);
        return (process.ExitCode, output);
    }
}
