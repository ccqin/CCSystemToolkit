using System.Diagnostics;
using AdbMcpTool.Core;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolkit.Shell;
using Toolkit.Shell.Storage;

namespace AdbMcpTool.Ui;

public sealed partial class AdbViewModel(IToolHost host) : ObservableObject
{
    private static readonly AdbMcpRuntime Runtime = AdbMcpRuntime.Instance;
    private CancellationTokenSource? _page, _mirror;
    private bool _loading;
    private readonly SemaphoreSlim _wake = new(0, 1);
    internal event Action<Frame?>? Display;
    [ObservableProperty] private string pathText = Runtime.PathSetting;
    [ObservableProperty] private AdbDevice[] devices = [];
    [ObservableProperty] private AdbDevice? device;
    [ObservableProperty] private string status = "正在查找设备…";
    [ObservableProperty] private string metrics = "";
    [ObservableProperty] private bool running;
    [ObservableProperty] private bool hasFrame;
    [ObservableProperty] private string filter = "全部";
    [ObservableProperty] private AdbRecord[] records = [];
    public string[] Sources { get; } = ["全部", "AI", "手动", "系统"];
    public bool Allowed => Runtime.Authorized;
    public bool Enabled => Runtime.Enabled;
    public bool Online => Device?.Online == true && Device == Runtime.Selected;
    public bool CanGrant => Online && Enabled;
    partial void OnFilterChanged(string value) => Reload();
    private void Reload() => Records = Runtime.History().Where(r => Filter == "全部" || r.Source == Filter).ToArray();
    [RelayCommand] private void Clear() => Runtime.Clear();

    internal void Attach()
    {
        _page = new();
        Runtime.Changed += Changed;
        Runtime.StateChanged += Changed;
        Reload();
        _ = Refresh();
    }
    internal void Detach()
    {
        Runtime.Changed -= Changed;
        Runtime.StateChanged -= Changed;
        _page?.Cancel();
        _page?.Dispose();
        _page = null;
        Pause();
    }
    private void Changed() => Dispatcher.UIThread.Post(() =>
    {
        if (_page == null) return;
        if (Runtime.Selected == null && Device != null) { Device = null; Status = "设备通信中断，请刷新设备"; }
        NotifyConnection();
        Reload();
        if (Running && _wake.CurrentCount == 0) _wake.Release();
    });
    private void NotifyConnection()
    {
        OnPropertyChanged(nameof(Online));
        OnPropertyChanged(nameof(CanGrant));
        OnPropertyChanged(nameof(Allowed));
        OnPropertyChanged(nameof(Enabled));
    }
    partial void OnDeviceChanged(AdbDevice? value)
    {
        if (_loading) return;
        Stop();
        Runtime.Select(value);
        Status = value?.Status ?? "请选择设备";
        NotifyConnection();
        if (value != null) Runtime.Record("系统", value.Status);
    }
    [RelayCommand]
    private async Task Refresh()
    {
        if (_page == null) return;
        var ct = _page.Token;
        var path = PathText.Trim().Trim('"');
        try
        {
            var list = await AdbMcpRuntime.Devices(path, ct);
            if (ct.IsCancellationRequested) return;
            if (path != Runtime.PathSetting) SettingsStore.Set("adbmcp.path", path);
            var previous = Runtime.Selected;
            var chosen = list.FirstOrDefault(d => d == previous) ?? (previous == null && list.Length == 1 ? list[0] : null);
            if (previous != chosen) Pause();
            _loading = true;
            Devices = list;
            Device = chosen;
            _loading = false;
            Runtime.Select(chosen);
            NotifyConnection();
            Status = chosen?.Status ?? (list.Length == 0 ? "未发现设备，请连接手机并启用 USB 调试" : "请选择要操作的设备");
            if (previous != chosen) Runtime.Record("系统", Status);
            if (Runtime.ResumeMirror && !Running) Start();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Runtime.Select(null);
            Device = null;
            Devices = [];
            Error(ex);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
    }

    [RelayCommand] private void Start()
    {
        if (!Online || Running || _page == null) return;
        Runtime.ResumeMirror = Running = true;
        Status = "镜像中";
        _mirror = CancellationTokenSource.CreateLinkedTokenSource(_page.Token);
        _ = Mirror(Device!, _mirror.Token);
    }
    [RelayCommand] private void Stop()
    {
        Runtime.ResumeMirror = false;
        Pause();
        Status = "已停止镜像";
    }
    private void Pause()
    {
        _mirror?.Cancel();
        _mirror?.Dispose();
        _mirror = null;
        Running = HasFrame = false;
        Metrics = "";
        Display?.Invoke(null);
    }
    private async Task Mirror(AdbDevice d, CancellationToken ct)
    {
        try
        {
            var clock = Stopwatch.StartNew();
            while (!ct.IsCancellationRequested)
            {
                var frame = await Runtime.Capture(d, ct);
                ct.ThrowIfCancellationRequested();
                Display?.Invoke(frame);
                HasFrame = true;
                Metrics = $"{frame.Width} × {frame.Height}   {1 / Math.Max(0.001, clock.Elapsed.TotalSeconds):F1} FPS";
                clock.Restart();
                await _wake.WaitAsync(100, ct);
            }
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) { Stop(); Error(ex); } }
    }
    internal void Error(Exception ex)
    {
        Status = ex.Message;
        host.Log(AdbMcpToolModule.ToolTitle, "✘ " + Status);
    }
    [RelayCommand] internal Task Key(string key) => Perform((d, ct) => Runtime.Key(d, key, ct));
    internal Task Gesture(int x, int y, int x2, int y2, int ms) => Perform((d, ct) => Runtime.Gesture(d, x, y, x2, y2, ms, ct));
    internal async Task Perform(Func<AdbDevice, CancellationToken, Task> op)
    {
        if (!Online || _page == null) return;
        var ct = _page.Token;
        try { await op(Device!, ct); }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Error(ex); }
    }
}
