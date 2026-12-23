using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AdbMcpTool.Core;

// transport_id 绑定一次物理连接，拔插同序列号也不能沿用旧授权。
public sealed record AdbDevice(string Exe, string Serial, string Model, string State, int Transport)
{
    public bool Online => State == "device" && Transport > 0;
    public string Status => State switch
    {
        "device" when Online => "已连接",
        "device" => "请更新 Android SDK Platform-Tools",
        "unauthorized" => "请在手机上允许 USB 调试",
        "offline" => "设备离线",
        _ => "设备不可用"
    };
    public override string ToString() => $"{Model}  {Serial} · {Status}";
}

public sealed record Frame(byte[] Png, int Width, int Height);

internal static class AdbService
{
    public static string Detect()
    {
        var sdk = Environment.GetEnvironmentVariable("ANDROID_HOME") ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(x => x.Trim(' ', '"'))
            .Prepend(Path.Combine(sdk, "platform-tools")).Where(Path.IsPathFullyQualified)
            .Select(x => Path.Combine(x, "adb.exe")).FirstOrDefault(File.Exists) ?? "";
    }

    private static async Task<byte[]> Run(string exe, CancellationToken cancel, params string[] args)
    {
        if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe) || !Path.GetFileName(exe).Equals("adb.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请先选择有效的 adb.exe");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        cancel.ThrowIfCancellationRequested();
        using var p = Process.Start(start) ?? throw new InvalidOperationException("无法启动 ADB");
        using var registration = timeout.Token.Register(() => { try { p.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        using var data = new MemoryStream();
        var error = p.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await Task.WhenAll(error, p.StandardOutput.BaseStream.CopyToAsync(data, timeout.Token), p.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new TimeoutException("ADB 超时，请检查连接"); }
        // 原始 stderr 可能含输入文本或设备标识，不传入日志或网关。
        if (p.ExitCode != 0) throw new IOException("ADB 执行失败，请刷新设备并检查调试授权");
        return data.ToArray();
    }

    public static async Task<AdbDevice[]> List(string exe, CancellationToken ct)
    {
        var text = Encoding.UTF8.GetString(await Run(exe, ct, "devices", "-l").ConfigureAwait(false));
        var devices = new List<AdbDevice>();
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries))
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || line.StartsWith("List of devices") || line.StartsWith('*')) continue;
            string? Value(string key) => fields.FirstOrDefault(x => x.StartsWith(key, StringComparison.Ordinal))?[key.Length..];
            int.TryParse(Value("transport_id:"), out var id);
            devices.Add(new(exe, fields[0], Value("model:") ?? "Android", fields[1], id));
        }
        return devices.ToArray();
    }

    private static Task<byte[]> Device(AdbDevice d, CancellationToken ct, params string[] args) =>
        Run(d.Exe, ct, ["-t", d.Transport.ToString(), ..args]);

    public static async Task<Frame> Capture(AdbDevice d, CancellationToken ct)
    {
        var png = await Device(d, ct, "exec-out", "screencap", "-p").ConfigureAwait(false);
        if (png.Length < 45 || !png.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) || !png.AsSpan(^8..^4).SequenceEqual("IEND"u8))
            throw new IOException("未获取完整 PNG，请检查设备或更新 ADB");
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if (width <= 0 || height <= 0 || (long)width * height > 40000000) throw new IOException("截图尺寸异常");
        return new(png, width, height);
    }

    public static async Task<string> Power(AdbDevice d, CancellationToken ct)
    {
        var text = Encoding.UTF8.GetString(await Device(d, ct, "shell", "dumpsys", "power").ConfigureAwait(false));
        return Regex.Match(text, @"mWakefulness=(Awake|Asleep|Dozing|Dreaming)\b") is { Success: true } m ? m.Groups[1].Value : "未知";
    }

    public static readonly string[] Keys = ["BACK", "HOME", "APP_SWITCH", "POWER", "VOLUME_UP", "VOLUME_DOWN", "WAKEUP", "ENTER", "DEL"];
    public static Task Key(AdbDevice d, string key, CancellationToken ct) => Keys.Contains(key)
        ? Device(d, ct, "shell", "input", "keyevent", "KEYCODE_" + key) : throw new ArgumentException("不支持该按键");

    public static Task Text(AdbDevice d, string text, CancellationToken ct)
    {
        // adb shell 会再次解释参数。仅支持普通 ASCII 文本，不接受命令、换行和转义。
        if (!Regex.IsMatch(text, @"\A[a-zA-Z0-9 .,/@_+:=-]{1,256}\z")) throw new ArgumentException("仅支持 1–256 位普通英文、数字、空格和 . , / @ _ + : = -");
        return Device(d, ct, "shell", "input", "text", text.Replace(" ", "%s"));
    }

    public static Task Gesture(AdbDevice d, int x, int y, int endX, int endY, int duration, CancellationToken ct)
    {
        if (x < 0 || y < 0 || endX < 0 || endY < 0 || duration is < 0 or > 3000) throw new ArgumentException("坐标或滑动时间越界");
        return duration == 0 ? Device(d, ct, "shell", "input", "tap", $"{x}", $"{y}")
            : Device(d, ct, "shell", "input", "swipe", $"{x}", $"{y}", $"{endX}", $"{endY}", $"{duration}");
    }
}
