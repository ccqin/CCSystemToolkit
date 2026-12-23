using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AdbMcpTool.Core;

// transport_id 绑定一次物理连接，拔插同序列号也不能沿用旧授权。
public sealed record AdbDevice(string Exe, string Serial, string Model, string State, int Transport)
{
    public AdbDisplay? Display { get; internal init; }
    public AdbDevice Connection => Display == null ? this : this with { Display = null };
    public bool Online => State == "device" && Transport > 0;
    public string Status => State switch
    {
        "device" when Online => "已连接",
        "device" => "请更新 Android SDK Platform-Tools",
        "unauthorized" => "请在手机上允许 USB 调试",
        "offline" => "设备离线",
        _ => "设备不可用"
    };
    public override string ToString() => $"{Model}  {Serial} · {Status}" + (Display is { } s ? $" · 屏幕 {s.Id} ({s.Width}×{s.Height})" : "");
}

public sealed record AdbDisplay(int Id, string Physical, int Width, int Height);

public sealed record Frame(byte[] Png, int Width, int Height);

public sealed class FrameUnavailableException(Exception cause)
    : Exception("设备在线，暂时无法截图（可能是锁屏保护），请在手机上确认当前画面。", cause);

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

    private static Task<byte[]> Run(string exe, CancellationToken cancel, params string[] args) =>
        RunProcess(exe, cancel, args, null);

    private static async Task<byte[]> RunProcess(string exe, CancellationToken cancel, string[] args, string? input, bool installing = false)
    {
        if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe) || !Path.GetFileName(exe).Equals("adb.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请先选择有效的 adb.exe");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input != null };
        if (input != null) start.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(installing ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(12));
        cancel.ThrowIfCancellationRequested();
        using var p = Process.Start(start) ?? throw new InvalidOperationException("无法启动 ADB");
        using var registration = timeout.Token.Register(() => { try { p.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        using var data = new MemoryStream();
        var error = p.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            if (input != null)
            {
                await p.StandardInput.WriteAsync((input + "\n").AsMemory(), timeout.Token).ConfigureAwait(false);
                p.StandardInput.Close();
            }
            await Task.WhenAll(error, p.StandardOutput.BaseStream.CopyToAsync(data, timeout.Token), p.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new TimeoutException(installing ? "安装等待超过 5 分钟，请在手机上检查安装结果。" : "ADB 超时，请检查连接");
        }
        if (installing)
        {
            var output = Encoding.UTF8.GetString(data.GetBuffer(), 0, (int)data.Length) + "\n" + await error.ConfigureAwait(false);
            var code = Regex.Match(output, @"\bINSTALL_(?:FAILED|PARSE_FAILED)_[A-Z0-9_]{1,80}\b").Value;
            if (p.ExitCode != 0 || code.Length > 0 || !Regex.IsMatch(output, @"(?m)^Success\s*$"))
                throw new IOException(InstallError(code));
        }
        // 原始 stderr 可能含输入文本或设备标识，不传入日志或网关。
        if (p.ExitCode != 0) throw new IOException("ADB 执行失败，请刷新设备并检查调试授权");
        return data.ToArray();
    }

    private static string InstallError(string code)
    {
        var reason = code switch
        {
            "INSTALL_FAILED_UPDATE_INCOMPATIBLE" => "与已安装应用的签名不一致",
            "INSTALL_FAILED_VERSION_DOWNGRADE" => "安装包版本低于已安装版本",
            "INSTALL_FAILED_INSUFFICIENT_STORAGE" => "手机存储空间不足",
            "INSTALL_FAILED_USER_RESTRICTED" or "INSTALL_FAILED_ABORTED" => "手机拒绝了安装，请检查手机上的确认提示或 USB 安装设置",
            "INSTALL_FAILED_NO_MATCHING_ABIS" => "安装包与手机处理器架构不匹配",
            "INSTALL_FAILED_OLDER_SDK" => "手机 Android 版本过低",
            "INSTALL_FAILED_MISSING_SPLIT" => "缺少拆分包，请选择完整的单文件 APK",
            "INSTALL_FAILED_INVALID_APK" or "INSTALL_PARSE_FAILED_NOT_APK" => "安装包无效或损坏",
            _ => "请检查手机连接、安装包和手机上的提示"
        };
        return code.Length == 0 ? $"未确认安装成功，{reason}。" : $"安装失败：{reason}（{code}）";
    }

    public static async Task InstallApk(AdbDevice d, string path, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".apk", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(path) || new FileInfo(path).Length == 0)
            throw new ArgumentException("请选择存在且非空的本地 APK 文件。");
        if (!(await List(d.Exe, ct).ConfigureAwait(false)).Contains(d.Connection))
            throw new IOException("手机连接已改变，请重新选择设备和安装包。");
        await RunProcess(d.Exe, ct, ["-t", d.Transport.ToString(), "install", "-r", path], null, installing: true).ConfigureAwait(false);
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

    // screencap 要物理屏号，input 要逻辑屏号；两者不能混用。
    public static async Task<AdbDevice> LitDisplay(AdbDevice d, CancellationToken ct)
    {
        var info = Encoding.UTF8.GetString(await Device(d, ct, "shell", "dumpsys", "display").ConfigureAwait(false));
        var lit = new HashSet<AdbDisplay>();
        foreach (var line in info.Split('\n'))
        {
            if (!line.Contains("mBaseDisplayInfo=DisplayInfo{") || !line.Contains("state ON,")) continue;
            var id = Regex.Match(line, @"\bdisplayId (\d+)");
            var physical = Regex.Match(line, @"uniqueId ""local:(\d+)""");
            var size = Regex.Match(line, @"\breal (\d+) x (\d+)");
            if (id.Success && physical.Success && size.Success)
                lit.Add(new(int.Parse(id.Groups[1].Value), physical.Groups[1].Value, int.Parse(size.Groups[1].Value), int.Parse(size.Groups[2].Value)));
        }
        if (lit.Count != 1) throw new InvalidOperationException("未找到唯一亮屏，请点亮目标屏幕后重试。");
        return d with { Display = lit.Single() };
    }

    private static Task<byte[]> SendInput(AdbDevice d, CancellationToken ct, params string[] args) =>
        Device(d, ct, d.Display is { } s ? ["shell", "input", "-d", s.Id.ToString(), ..args] : ["shell", "input", ..args]);

    public static async Task<Frame> Capture(AdbDevice d, CancellationToken ct)
    {
        var png = await Device(d, ct, d.Display is { } s ? ["exec-out", "screencap", "-d", s.Physical, "-p"] : ["exec-out", "screencap", "-p"]).ConfigureAwait(false);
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
    private static async Task<bool> Locked(AdbDevice d, CancellationToken ct)
    {
        var policy = Encoding.UTF8.GetString(await Device(d, ct, "shell", "dumpsys", "window", "policy").ConfigureAwait(false));
        return Regex.IsMatch(policy, @"(?m)^\s*showingAndNotOccluded=true\s*$");
    }

    public static async Task WakeForPin(AdbDevice d, CancellationToken ct)
    {
        await Key(d, "WAKEUP", ct).ConfigureAwait(false);
        await Task.Delay(450, ct).ConfigureAwait(false);
        if (!await Locked(d, ct).ConfigureAwait(false)) throw new InvalidOperationException("未检测到锁屏，请在手机上确认。");
        if (d.Display is { } screen)
        {
            if (await LitDisplay(d, ct).ConfigureAwait(false) != d) throw new InvalidOperationException("亮屏已改变，请重新选择屏幕。");
            await Gesture(d, screen.Width / 2, screen.Height * 4 / 5, screen.Width / 2, screen.Height / 5, 300, ct).ConfigureAwait(false);
            return;
        }
        var sizes = Regex.Matches(Encoding.UTF8.GetString(await Device(d, ct, "shell", "wm", "size").ConfigureAwait(false)), @"(\d+)x(\d+)");
        if (sizes.Count == 0) throw new InvalidOperationException("无法读取屏幕尺寸，请手动上滑。");
        int x = int.Parse(sizes[^1].Groups[1].Value) / 2, height = int.Parse(sizes[^1].Groups[2].Value);
        await Gesture(d, x, height * 4 / 5, x, height / 5, 300, ct).ConfigureAwait(false);
    }

    public static void ValidatePin(string pin)
    {
        if (!Regex.IsMatch(pin, @"\A[ -~]{1,64}\z") || pin.Contains("%s"))
            throw new ArgumentException("请输入 1–64 位可打印 ASCII 字符，不支持 %s 组合。");
    }

    public static async Task SubmitPin(AdbDevice d, string pin, CancellationToken ct)
    {
        ValidatePin(pin);
        if (!(await List(d.Exe, ct).ConfigureAwait(false)).Contains(d.Connection)) throw new IOException("设备连接已改变");
        if (d.Display != null && await LitDisplay(d, ct).ConfigureAwait(false) != d) throw new InvalidOperationException("亮屏已改变，未发送密码。");
        if (!await Locked(d, ct).ConfigureAwait(false))
            throw new InvalidOperationException("未确认锁屏状态，未发送密码。");
        // 仅通过标准输入传递，不拼进 adb 命令行；手机端按字面量读取一次，不重试。
        var target = d.Display is { } display ? $" -d {display.Id}" : "";
        await RunProcess(d.Exe, ct, ["-t", d.Transport.ToString(), "shell", "-T",
            $"IFS= read -r value && input{target} text \"$value\""], pin.Replace(" ", "%s")).ConfigureAwait(false);
        await Task.Delay(350, ct).ConfigureAwait(false);
        if (await Locked(d, ct).ConfigureAwait(false)) await Key(d, "ENTER", ct).ConfigureAwait(false);
    }

    public static Task Key(AdbDevice d, string key, CancellationToken ct) => Keys.Contains(key)
        ? SendInput(d, ct, "keyevent", "KEYCODE_" + key) : throw new ArgumentException("不支持该按键");

    public static Task Text(AdbDevice d, string text, CancellationToken ct)
    {
        // adb shell 会再次解释参数。仅支持普通 ASCII 文本，不接受命令、换行和转义。
        if (!Regex.IsMatch(text, @"\A[a-zA-Z0-9 .,/@_+:=-]{1,256}\z")) throw new ArgumentException("仅支持 1–256 位普通英文、数字、空格和 . , / @ _ + : = -");
        return SendInput(d, ct, "text", text.Replace(" ", "%s"));
    }

    public static Task Gesture(AdbDevice d, int x, int y, int endX, int endY, int duration, CancellationToken ct)
    {
        if (x < 0 || y < 0 || endX < 0 || endY < 0 || duration is < 0 or > 3000) throw new ArgumentException("坐标或滑动时间越界");
        return duration == 0 ? SendInput(d, ct, "tap", $"{x}", $"{y}")
            : SendInput(d, ct, "swipe", $"{x}", $"{y}", $"{endX}", $"{endY}", $"{duration}");
    }
}
