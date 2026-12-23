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
    private int _scanVersion;
    private string? _appliedPath;
    private readonly SemaphoreSlim _wake = new(0, 1);
    internal event Action<Frame?>? Display;
    [ObservableProperty] private string pathText = Runtime.PathSetting;
    [ObservableProperty] private AdbDevice[] devices = [];
    [ObservableProperty] private AdbDevice? device;
    [ObservableProperty] private string status = "正在查找设备…";
    [ObservableProperty] private string metrics = "";
    private CancellationTokenSource? _install;
    private (AdbDevice Device, string Path)? _pendingApk;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasApkPrompt))] private string apkPrompt = "";
    [ObservableProperty] private bool installing;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasInstallMessage))] private string installMessage = "";
    public bool HasApkPrompt => ApkPrompt.Length != 0;
    public bool HasInstallMessage => InstallMessage.Length != 0;
    [ObservableProperty] private bool running;
    [ObservableProperty] private string mirrorHint = "选择在线设备后开始镜像";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGrant))] private bool pinBusy;
    [ObservableProperty] private bool hasFrame;
    [ObservableProperty] private string filter = "全部";
    [ObservableProperty] private AdbRecord[] records = [];
    public string[] Sources { get; } = ["全部", "AI", "手动", "系统"];
    public bool PinReady => Runtime.PinReady;
    public bool Allowed => Runtime.Authorized;
    public bool Enabled => Runtime.Enabled;
    public bool Online => Device?.Online == true && Device == Runtime.Selected;
    public bool CanGrant => Online && Enabled && !PinBusy;
    partial void OnFilterChanged(string value) => Reload();
    private void Reload() => Records = Runtime.History().Where(r => Filter == "全部" || r.Source == Filter).ToArray();
    [RelayCommand] private void Clear() => Runtime.Clear();

    internal void Attach()
    {
        _page = new();
        Runtime.Changed += Changed;
        Runtime.StateChanged += Changed;
        Reload();
        _ = WatchDevices(_page.Token);
    }
    private async Task WatchDevices(CancellationToken ct)
    {
        try
        {
            await Refresh();
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(2000, ct);
                // 镜像本身会检测掉线。只轮询已应用的路径，不执行用户正在编辑的路径。
                if (!Running && !RefreshCommand.IsRunning && _appliedPath != null)
                    await Scan(_appliedPath, ct, automatic: true);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
    internal void Detach()
    {
        Runtime.Changed -= Changed;
        Runtime.StateChanged -= Changed;
        ResetConsole();
        CancelApk();
        InstallMessage = "";
        _page?.Cancel();
        _page?.Dispose();
        _page = null;
        Pause();
    }
    private void Changed() => Dispatcher.UIThread.Post(() =>
    {
        if (_page == null) return;
        if (Runtime.Selected == null && Device != null)
        {
            ++_scanVersion;
            Pause();
            SetDevices([], null);
            Status = "原连接已断开，正在重新检测设备…";
        }
        NotifyConnection();
        Reload();
        if (Running && _wake.CurrentCount == 0) _wake.Release();
    });
    private void NotifyConnection()
    {
        OnPropertyChanged(nameof(Online));
        OnPropertyChanged(nameof(CanGrant));
        OnPropertyChanged(nameof(PinReady));
        OnPropertyChanged(nameof(Allowed));
        OnPropertyChanged(nameof(Enabled));
    }
    partial void OnDeviceChanged(AdbDevice? value)
    {
        if (_loading) return;
        ResetConsole();
        CancelApk();
        ++_scanVersion;
        Stop();
        Runtime.Select(value);
        Status = value?.Status ?? "请选择设备";
        NotifyConnection();
        if (value != null) Runtime.Record("系统", value.Status);
    }
    private void SetDevices(AdbDevice[] list, AdbDevice? chosen)
    {
        if (chosen != Device) ResetConsole();
        if (chosen != _pendingApk?.Device) CancelApk();
        _loading = true;
        try { Devices = list; Device = chosen; }
        finally { _loading = false; }
    }

    [RelayCommand]
    private Task Refresh() => _page == null ? Task.CompletedTask :
        Scan(PathText.Trim().Trim('"'), _page.Token, automatic: false);

    private async Task Scan(string path, CancellationToken ct, bool automatic)
    {
        var version = ++_scanVersion;
        var before = Runtime.Selected;
        if (!automatic && _appliedPath != path) _appliedPath = null;
        try
        {
            var list = await AdbMcpRuntime.Devices(path, ct);
            if (ct.IsCancellationRequested || version != _scanVersion) return;
            _appliedPath = path;
            if (before != Runtime.Selected || (automatic && Running)) return;
            if (!automatic && path != Runtime.PathSetting) SettingsStore.Set<string>("adbmcp.path", path);
            var previous = Runtime.Selected;
            if (previous?.Display != null)
            {
                var index = Array.IndexOf(list, previous.Connection);
                if (index >= 0) list[index] = previous;
            }
            // 同序列号的新连接只恢复选择，不复用旧 transport、屏幕、镜像或 AI 授权。
            var chosen = list.FirstOrDefault(d => d == previous);
            var last = Runtime.LastSerial;
            if (chosen == null && list.Length == 1 && (last == null || list[0].Serial == last)) chosen = list[0];
            if (automatic && chosen == Device && list.SequenceEqual(Devices) &&
                (list.Length > 0 || Status.StartsWith("暂未发现设备", StringComparison.Ordinal))) return;
            if (previous != chosen) Pause();
            SetDevices(list, chosen);
            Runtime.Select(chosen);
            NotifyConnection();
            Status = chosen?.Status ?? (list.Length == 0 ? "暂未发现设备，正在自动检测，请确认 USB 调试已启用" : $"发现 {list.Length} 台设备，请在下拉框中选择");
            if (previous != chosen) Runtime.Record("系统", Status);
            if (Runtime.ResumeMirror && !Running) Start();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (version != _scanVersion || before != Runtime.Selected) return;
            Pause();
            Runtime.Select(null);
            SetDevices([], null);
            NotifyConnection();
            if (automatic) Status = "设备检测失败，正在重试：" + ex.Message;
            else Error(ex);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
    }

    [ObservableProperty] private string commandLine = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOutput))] private string commandOutput = "";
    public bool HasOutput => !string.IsNullOrEmpty(CommandOutput);
    private int _consoleVersion;

    [RelayCommand] private void ResetConsole()
    {
        ++_consoleVersion;
        ExecuteAdbCommand.Cancel();
        CommandLine = CommandOutput = "";
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ExecuteAdb(CancellationToken ct)
    {
        if (_page == null || !Online || Device is not { } target) return;
        var version = _consoleVersion;
        CommandOutput = $"正在执行 · {target.Serial}";
        string result;
        try { result = await Runtime.RunLocalCommand(target, CommandLine, ct); }
        catch (OperationCanceledException) { result = "已停止"; }
        catch (Exception ex) { result = ex.Message; }
        if (version == _consoleVersion && target == Runtime.Selected) CommandOutput = result;
    }

    internal void PrepareApk(AdbDevice target, string path)
    {
        if (_page == null || Installing) return;
        if (!Online || Device != target) { InstallMessage = "设备已改变，请重新选择安装包。"; return; }
        _pendingApk = (target, path);
        InstallMessage = "";
        ApkPrompt = $"安装包：{path}\n目标：{target.Model}（{target.Serial}）\n如已安装同一应用，将尝试覆盖更新并保留数据。请只安装可信来源的 APK。";
    }

    [RelayCommand] private void CancelApk()
    {
        _pendingApk = null;
        ApkPrompt = "";
    }

    [RelayCommand] private void StopInstall() => _install?.Cancel();

    [RelayCommand] private async Task ConfirmApk()
    {
        if (_pendingApk is not { } apk || Installing || _page == null) return;
        CancelApk();
        if (!Online || Device != apk.Device) { InstallMessage = "设备已改变，未开始安装。"; return; }
        var page = _page;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(page.Token);
        _install = cancellation;
        Installing = true;
        InstallMessage = "正在安装 APK，请留意手机上的确认提示。离开页面或切换设备会停止等待。";
        string result;
        try
        {
            await Runtime.InstallApk(apk.Device, apk.Path, cancellation.Token);
            result = $"安装成功：{Path.GetFileName(apk.Path)}";
        }
        catch (OperationCanceledException) { result = "已停止等待，手机可能仍在安装，请在原设备上确认结果。"; }
        catch (Exception ex) { result = ex.Message; }
        finally { _install = null; Installing = false; }
        if (page == _page) InstallMessage = result;
    }

    [RelayCommand] private Task UseLitDisplay() => Perform(async (d, ct) =>
    {
        var target = await Runtime.LitDisplay(d, ct);
        if (ct.IsCancellationRequested || Device != d || Runtime.Selected != d) return;
        if (target != d)
        {
            Pause();
            ++_scanVersion;
            SetDevices(Devices.Select(item => item == d ? target : item).ToArray(), target);
            Runtime.Select(target);
            NotifyConnection();
        }
        Start();
        Status = $"镜像中 · 屏幕 {target.Display!.Id} · {target.Display.Width} × {target.Display.Height}";
    });

    [RelayCommand] private void Start()
    {
        if (!Online || Running || _page == null) return;
        Runtime.ResumeMirror = Running = true;
        MirrorHint = "正在获取画面…";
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
        MirrorHint = "选择在线设备后开始镜像";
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
                Frame frame;
                try
                {
                    frame = await Runtime.Capture(d, ct);
                    ct.ThrowIfCancellationRequested();
                    Display?.Invoke(frame);
                }
                catch (Exception ex) when (ex is FrameUnavailableException or InvalidDataException)
                {
                    ct.ThrowIfCancellationRequested();
                    if (HasFrame) Display?.Invoke(null);
                    HasFrame = false;
                    Metrics = "等待画面";
                    MirrorHint = "设备在线，暂时无法截图\n可能是锁屏保护，正在自动重试…";
                    await _wake.WaitAsync(1200, ct);
                    clock.Restart();
                    continue;
                }
                HasFrame = true;
                Metrics = $"{frame.Width} × {frame.Height}   {1 / Math.Max(0.001, clock.Elapsed.TotalSeconds):F1} FPS";
                clock.Restart();
                await _wake.WaitAsync(100, ct);
            }
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) { Stop(); Error(ex); } }
    }
    [RelayCommand] private Task WakeForPin() => Perform(async (d, ct) =>
    {
        await Runtime.WakeForPin(d, ct);
        if (Device == d) Status = "已唤醒并上滑，请确认手机显示空白密码框。";
    });
    internal async Task SubmitPin(string pin)
    {
        if (PinBusy) return;
        PinBusy = true;
        try
        {
            await Perform(async (d, ct) =>
            {
                await Runtime.SubmitPin(d, pin, ct);
                if (Device != d || ct.IsCancellationRequested) return;
                Status = "已发送一次，请在手机上确认解锁结果。";
                if (Running && _wake.CurrentCount == 0) _wake.Release();
            });
        }
        finally { PinBusy = false; }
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
