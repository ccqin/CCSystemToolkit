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
    public AdbDevice? Selected { get { lock (_sync) return _selected; } }
    public bool Authorized { get { lock (_sync) return _grant != null; } }
    public event Action? Changed;
    public event Action<AdbDevice, int, int, bool>? Pointed;
    public string PathSetting => SettingsStore.Get<string>("adbmcp.path") ?? AdbService.Detect();
    public bool ResumeMirror { get; set; }
    public static Task<AdbDevice[]> Devices(string path, CancellationToken ct) => AdbService.List(path, ct);

    public void Select(AdbDevice? device)
    {
        lock (_sync)
        {
            if (_selected == device) return;
            _session.Cancel();
            _session.Dispose();
            _session = new();
            Revoke();
            _selected = device;
            _shared = null;
            ResumeMirror = false;
        }
        Changed?.Invoke();
    }

    private void Revoke()
    {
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
        bool ai = false, bool input = false, CancellationToken? grant = null)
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
                if (ai && !(await Devices(device.Exe, token).ConfigureAwait(false)).Contains(device))
                    throw new IOException("设备连接已改变，请重新授权");
                if (input) _shared = null;
                var value = await work(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return value;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException && !token.IsCancellationRequested)
            {
                Select(null);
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
        }, ct, grant.HasValue, grant: grant);
    }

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
