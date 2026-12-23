using System.Diagnostics;
using Toolkit.Shell.Storage;

namespace AdbMcpTool.Core;

public sealed partial class AdbMcpRuntime
{
    public static AdbMcpRuntime Instance { get; } = new();
    private AdbMcpRuntime() { }
    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly object _sync = new();
    private AdbDevice? _selected;
    private CancellationTokenSource _session = new();
    private CancellationTokenSource? _grant;
    private Frame? _shared;
    private long _captured;
    private string? _lastSerial;
    public string? LastSerial { get { lock (_sync) return _lastSerial; } }
    public AdbDevice? Selected { get { lock (_sync) return _selected; } }
    public bool Authorized { get { lock (_sync) return _grant != null; } }
    public event Action? Changed;
    public event Action<AdbDevice, int, int, bool>? Pointed;
    public string PathSetting
    {
        get
        {
            var path = SettingsStore.Get<string>("adbmcp.path") ?? SettingsStore.Get("adbmcp.path");
            return path != null && Path.IsPathFullyQualified(path) && File.Exists(path) ? path : AdbService.Detect();
        }
    }
    public bool ResumeMirror { get; set; }
    public static Task<AdbDevice[]> Devices(string path, CancellationToken ct) => AdbService.List(path, ct);

    public Task<AdbDevice> LitDisplay(AdbDevice d, CancellationToken ct) => Run(d, t => AdbService.LitDisplay(d, t), ct);
    public void Select(AdbDevice? device) => Select(device, default);

    private void Select(AdbDevice? device, CancellationToken expected)
    {
        lock (_sync)
        {
            expected.ThrowIfCancellationRequested();
            if (_selected == device) return;
            _session.Cancel();
            _session.Dispose();
            _session = new();
            Revoke();
            _selected = device;
            if (device != null) _lastSerial = device.Serial;
            _shared = null;
            ResumeMirror = false;
        }
        Changed?.Invoke();
    }

    private char[]? _pendingPin;
    private long _armedAt;
    private Timer? _expiry;
    public bool PinReady { get { lock (_sync) return _pendingPin != null; } }

    private void ClearPinLocked()
    {
        _expiry?.Dispose();
        _expiry = null;
        if (_pendingPin != null) Array.Clear(_pendingPin);
        _pendingPin = null;
    }

    public void ArmPin(AdbDevice device, string pin)
    {
        AdbService.ValidatePin(pin);
        lock (_sync)
        {
            if (!Enabled || _grant == null || _selected != device || !device.Online)
                throw new InvalidOperationException("请先授权当前设备。");
            ClearPinLocked();
            _pendingPin = pin.ToCharArray();
            _armedAt = Stopwatch.GetTimestamp();
            var stamp = _armedAt;
            _expiry = new Timer(_ =>
            {
                lock (_sync)
                {
                    if (_armedAt != stamp || _pendingPin == null) return;
                    ClearPinLocked();
                }
                Changed?.Invoke();
            }, null, 60000, Timeout.Infinite);
        }
        Changed?.Invoke();
    }

    public void CancelPin()
    {
        lock (_sync) ClearPinLocked();
        Changed?.Invoke();
    }

    private Task UnlockOnce(AdbDevice device, CancellationToken grant)
    {
        char[] pending;
        lock (_sync)
        {
            if (_grant?.Token != grant || _selected != device || _pendingPin == null)
                throw new InvalidOperationException("请用户在 ADB 卡片中准备一次解锁，不要向 AI 发送密码。");
            pending = _pendingPin;
        }
        return Run(device, async token =>
        {
            string pin;
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (_pendingPin != pending || Stopwatch.GetElapsedTime(_armedAt).TotalSeconds >= 60)
                    throw new InvalidOperationException("单次授权已失效。");
                pin = new string(pending);
                ClearPinLocked();
            }
            Changed?.Invoke();
            await AdbService.SubmitPin(device, pin, token).ConfigureAwait(false);
            return true;
        }, default, ai: true, input: true, grant: grant);
    }

    private void Revoke()
    {
        ClearPinLocked();
        _grant?.Cancel();
        _grant?.Dispose();
        _grant = null;
    }

    public void Authorize(bool allow)
    {
        lock (_sync)
        {
            Revoke();
            if (allow && Enabled && _selected?.Online == true) _grant = new();
        }
        Record("系统", Authorized ? "已允许 AI 操作当前设备" : "已撤销 AI 操作授权");
    }

    // 同一设备的截图与输入串行；请求在排队前绑定授权，换机、撤权时取消旧请求。
    private async Task<T> Run<T>(AdbDevice device, Func<CancellationToken, Task<T>> work, CancellationToken ct,
        bool ai = false, bool input = false, CancellationToken? grant = null, bool capture = false)
    {
        CancellationTokenSource linked;
        lock (_sync)
        {
            if (!device.Online || _selected != device) throw new InvalidOperationException("请重新选择在线设备");
            if (ai && (!Enabled || _grant == null || grant != _grant.Token)) throw new InvalidOperationException("请在卡片中授权当前设备");
            linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _session.Token, grant ?? default);
        }
        using (linked)
        {
            var token = linked.Token;
            await _commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (ai && !(await Devices(device.Exe, token).ConfigureAwait(false)).Contains(device.Connection))
                    throw new IOException("设备连接已改变，请重新授权");
                if (input) _shared = null;
                var value = await work(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return value;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException && !token.IsCancellationRequested)
            {
                // 安全窗口可能拒绝 screencap；只有原连接不再可用时才清空选择。
                bool online;
                try { online = (await Devices(device.Exe, token).ConfigureAwait(false)).Contains(device.Connection); }
                catch (Exception check) when (check is IOException or TimeoutException) { online = false; }
                token.ThrowIfCancellationRequested();
                if (online)
                {
                    if (capture) throw new FrameUnavailableException(ex);
                    throw;
                }
                Select(null, token);
                Record("系统", "设备通信中断", false);
                throw;
            }
            finally { _commands.Release(); }
        }
    }

    public Task<Frame> Capture(AdbDevice device, CancellationToken ct, CancellationToken? grant = null)
    {
        var requested = Stopwatch.GetTimestamp();
        return Run(device, async token =>
        {
            // 只复用本次请求发起后完成的帧；输入命令会作废它。
            if (_shared is { } cached && _captured >= requested) return cached;
            var frame = await AdbService.Capture(device, token).ConfigureAwait(false);
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                _shared = frame;
                _captured = Stopwatch.GetTimestamp();
            }
            return frame;
        }, ct, grant.HasValue, grant: grant, capture: true);
    }

    private bool _installing;

    // 安装可能等待手机端确认，不占用镜像和手动输入的命令队列。
    public async Task InstallApk(AdbDevice device, string path, CancellationToken ct)
    {
        CancellationTokenSource linked;
        lock (_sync)
        {
            if (_selected != device || !device.Online) throw new InvalidOperationException("请重新选择在线设备。");
            if (_installing) throw new InvalidOperationException("已有安装任务正在进行。");
            linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _session.Token);
            _installing = true;
        }
        using (linked)
        {
            var start = Stopwatch.GetTimestamp();
            var ok = false;
            try
            {
                await AdbService.InstallApk(device, path, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                ok = true;
            }
            finally
            {
                lock (_sync) _installing = false;
                Record("手动", "安装 APK", ok, (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }
    }

    public Task WakeForPin(AdbDevice d, CancellationToken ct) =>
        Input(d, "唤醒密码盘", t => AdbService.WakeForPin(d, t), ct, null);

    public Task SubmitPin(AdbDevice d, string pin, CancellationToken ct) =>
        Run(d, async t =>
        {
            if (Authorized) throw new InvalidOperationException("请先取消 AI 授权，再手动输入密码。");
            await AdbService.SubmitPin(d, pin, t).ConfigureAwait(false);
            return true;
        }, ct, input: true);

    public Task Key(AdbDevice d, string key, CancellationToken ct, CancellationToken? grant = null) =>
        Input(d, "按键 " + (AdbService.Keys.Contains(key) ? key : "无效"), t => AdbService.Key(d, key, t), ct, grant);

    public Task Gesture(AdbDevice d, int x, int y, int x2, int y2, int ms, CancellationToken ct, CancellationToken? grant = null) =>
        Input(d, ms == 0 ? $"点击 ({x},{y})" : $"滑动 ({x},{y}) → ({x2},{y2})", async t =>
        {
            await AdbService.Gesture(d, x, y, x2, y2, ms, t).ConfigureAwait(false);
            Pointed?.Invoke(d, x, y, grant.HasValue);
        }, ct, grant);

    private async Task Input(AdbDevice d, string label, Func<CancellationToken, Task> send, CancellationToken ct, CancellationToken? grant)
    {
        var start = Stopwatch.GetTimestamp();
        var ok = false;
        try
        {
            await Run(d, async token => { await send(token).ConfigureAwait(false); return true; }, ct, grant.HasValue, true, grant).ConfigureAwait(false);
            ok = true;
        }
        finally { Record(grant.HasValue ? "AI" : "手动", label, ok, (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
    }
}
