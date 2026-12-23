using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AdbMcpTool.Core;

public sealed partial class AdbMcpRuntime
{
    // 仅供本机页面调用。独立于镜像队列，长命令不阻塞取帧。
    public async Task<string> RunLocalCommand(AdbDevice device, string line, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(line) || line.Length > 4096 || line.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ArgumentException("请输入一行 ADB 命令。");
        var command = Regex.Replace(line.Trim(), @"^(?i:adb(?:\.exe)?)(?:\s+|$)", "");
        var verb = Regex.Match(command, @"^[a-z][a-z0-9-]*(?=[ \t]|$)").Value;
        if (verb is not ("devices" or "version" or "help" or "shell" or "get-state" or "get-serialno" or
            "get-devpath" or "logcat" or "push" or "pull" or "install" or "uninstall" or "reboot" or "features"))
            throw new ArgumentException("不支持该命令或全局选项。目标设备由页面指定，请勿添加 -s 或 -t。");
        if (command == "shell") throw new ArgumentException("请在 shell 后填写命令，例如 shell wm size。");

        CancellationTokenSource session;
        lock (_sync)
        {
            if (_selected != device || !device.Online) throw new InvalidOperationException("请重新选择在线设备。");
            session = CancellationTokenSource.CreateLinkedTokenSource(ct, _session.Token);
        }
        using (session)
        {
            var token = session.Token;
            if (!(await Devices(device.Exe, token).ConfigureAwait(false)).Contains(device.Connection))
                throw new IOException("设备连接已改变，命令未执行。");
            // 保留 Windows 原生命令行引号；首个参数已限定为子命令，不允许覆盖连接选择。
            var info = new ProcessStartInfo(device.Exe, $"-t {device.Transport} {command}")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            token.ThrowIfCancellationRequested();
            using var process = Process.Start(info) ?? throw new IOException("无法启动 ADB。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            using var stop = timeout.Token.Register(() =>
            {
                try { process.Kill(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            process.StandardInput.Close();
            var output = ReadOutput(process.StandardOutput);
            var error = ReadOutput(process.StandardError);
            await Task.WhenAll(output, error, process.WaitForExitAsync()).ConfigureAwait(false);
            var stdout = await output;
            var stderr = await error;
            var status = token.IsCancellationRequested ? "已停止" : timeout.IsCancellationRequested ? "执行超时" : $"退出码：{process.ExitCode}";
            var sections = new List<string> { $"> {line}", status };
            if (stdout.Length > 0) sections.Add("[标准输出]\n" + stdout);
            if (stderr.Length > 0) sections.Add("[错误输出]\n" + stderr);
            return string.Join("\n\n", sections);
        }
    }

    private static async Task<string> ReadOutput(StreamReader reader)
    {
        const int limit = 65536;
        var text = new StringBuilder();
        var buffer = new char[4096];
        // 超出显示上限仍需排空管道，避免 ADB 写入阻塞。
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (count <= 0) break;
            if (text.Length <= limit)
                text.Append(buffer, 0, Math.Min(count, limit + 1 - text.Length));
        }
        return text.Length > limit ? text.ToString(0, limit) + "\n…输出已截断" : text.ToString().TrimEnd();
    }
}
