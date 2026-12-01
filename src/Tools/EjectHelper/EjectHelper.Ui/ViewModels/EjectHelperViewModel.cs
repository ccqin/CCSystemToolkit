using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EjectHelper.Core;
using Toolkit.Shell;

namespace EjectHelper.Ui.ViewModels;

/// <summary>左栏的设备行。</summary>
public sealed class StorageDeviceViewModel
{
    public required StorageDevice Model { get; init; }

    public string Name => Model.Name;
    public string DriveLetters => Model.DriveLettersText;
    public string SizeText => StorageDevice.FormatBytes(Model.Size);
    public string Glyph => "💾";

    /// <summary>副标题：类型 · 容量 · 各卷（卷标 + 文件系统）。</summary>
    public string SubText => $"{Model.Reason} · {SizeText}"
        + (Model.Volumes.Count > 0
            ? " · " + string.Join("  ", Model.Volumes.Select(v => $"{v.LabelOrNone}（{v.FileSystem}）"))
            : " · 无盘符");

    public bool IsEjectable => Model.IsEjectable;
    public string StatusText => Model.IsEjectable ? "可安全弹出" : "系统未标记为可移动";
    public string StateTag => Model.IsEjectable ? "ok" : "no";

    /// <summary>右上角的设备信息：各卷（盘符 / 卷标 / 文件系统 / 剩余空间）。</summary>
    public string VolumesText => Model.Volumes.Count == 0
        ? "没有带盘符的卷（只有设备本身，仍可弹出）"
        : string.Join(Environment.NewLine, Model.Volumes.Select(v =>
            $"{v.DriveLetter}\\  {v.LabelOrNone}  {v.FileSystem}  共 {StorageDevice.FormatBytes(v.TotalBytes)}，剩 {StorageDevice.FormatBytes(v.FreeBytes)}"));

    /// <summary>"详细信息"折叠区：磁盘、弹出目标、设备树。</summary>
    public string DetailText
    {
        get
        {
            var lines = new List<string>();
            foreach (var disk in Model.Disks)
                lines.Add($"磁盘 #{disk.DiskNumber}  {StorageDevice.BusTypeToText(disk.BusType)}  {StorageDevice.FormatBytes(disk.Size)}"
                    + (disk.RemovableMedia ? "  可移动介质" : "") + (disk.Serial.Length > 0 ? $"  序列号 {disk.Serial}" : ""));
            lines.Add($"弹出目标：{Model.EjectTargetName}{(Model.BusReportedName.Length > 0 ? $"（总线上报：{Model.BusReportedName}）" : "")}");
            lines.Add(Model.DeviceChain);
            return string.Join(Environment.NewLine, lines);
        }
    }
}

/// <summary>右栏的占用进程行。</summary>
public sealed class LockingProcessViewModel
{
    public required LockingProcess Model { get; init; }

    public int Pid => Model.Pid;
    public string ProcessName => Model.ProcessName;

    /// <summary>优先显示程序的自我描述（"Windows 资源管理器"），没有就显示进程名。</summary>
    public string DisplayName => Model.Description.Length > 0 ? Model.Description : Model.ProcessName;
    public string Kind => Model.ServiceName.Length > 0 ? $"{Model.Kind} · {Model.ServiceName}" : Model.Kind;

    /// <summary>样式选择器用的 ASCII 标签。</summary>
    public string KindTag => Model.Kind switch
    {
        "资源管理器" => "explorer",
        "服务" => "service",
        "系统进程" => "system",
        "COM 代理主机" => "com",
        "本程序" => "self",
        _ => "app",
    };

    public string HandleCountText => Model.Handles.Count.ToString();
    public string HandlesSummary => Model.HandlesSummary;
    public string PathsPreview => Model.PathsPreview;
    public string Company => Model.Company;
    public string PathText => Model.Path;

    public bool IsCurrentProcess => Model.Pid == Environment.ProcessId;

    /// <summary>资源管理器的主窗口是任务栏，"优雅关闭"对它没意义——用"重启资源管理器"。</summary>
    public bool IsExplorer => Model.Kind == "资源管理器";
}

/// <summary>右下角的句柄行。</summary>
public sealed class HandleHitViewModel
{
    public required HandleHit Model { get; init; }

    public string Kind => Model.Kind;
    public string HandleText => Model.HandleText;
    public string AccessText => $"0x{Model.Access:x8}";
    public string DisplayName => Model.DisplayName;
}

/// <summary>
/// 安全弹出主 VM：左栏设备列表（插拔自动刷新）→ 选中即查占用（系统句柄表）→ 弹出 / 优雅关闭 / 结束进程 / 强制关闭句柄。
/// 危险操作（结束进程、强制关闭句柄、重启资源管理器）走两段式：先出现「确认继续」，点了才执行。
/// </summary>
public partial class EjectHelperViewModel : ObservableObject
{
    private readonly IToolHost _host;
    private readonly DispatcherTimer _debounce;
    private DeviceNotifier? _notifier;
    private CancellationTokenSource? _scanCts;
    private Func<Task>? _pendingAction;
    private bool _detached;

    /// <summary>右栏现在显示的是哪个设备的占用（弹出目标 + 各卷的 NT 设备名）：选中项还是它就不重扫。</summary>
    private string? _displayedKey;

    /// <summary>正在重建设备列表：Devices.Clear() 的瞬间列表框会把选中项回写成 null（AGENTS 踩坑 14），这期间忽略选中项变化。</summary>
    private bool _rebuilding;

    public ObservableCollection<StorageDeviceViewModel> Devices { get; } = [];
    public ObservableCollection<LockingProcessViewModel> Occupants { get; } = [];
    public ObservableCollection<HandleHitViewModel> Handles { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EjectCommand), nameof(OpenInExplorerCommand), nameof(ScanCommand))]
    private StorageDeviceViewModel? _selectedDevice;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GracefulCloseCommand), nameof(KillCommand), nameof(ForceCloseCommand))]
    private LockingProcessViewModel? _selectedOccupant;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EjectCommand), nameof(ScanCommand), nameof(GracefulCloseCommand), nameof(KillCommand),
        nameof(ForceCloseCommand), nameof(ConfirmCommand), nameof(CancelPendingCommand))]
    private bool _isBusy;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _statusText = "正在枚举设备…";
    [ObservableProperty] private string _occupantSummary = "";

    /// <summary>非空 = 有一条危险操作在等确认。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPending))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand), nameof(CancelPendingCommand))]
    private string _pendingText = "";

    public bool HasPending => PendingText.Length > 0;
    public bool HasDevices => Devices.Count > 0;
    public bool IsElevated => _host.IsElevated;
    public string DevicesHeaderText => Devices.Count == 0 ? "可弹出设备" : $"可弹出设备（{Devices.Count}）";
    public string OccupantsHeaderText => Occupants.Count == 0 ? "占用进程" : $"占用进程（{Occupants.Count}）";
    public string HandlesHeaderText => SelectedOccupant is null
        ? "打开的文件 / 目录"
        : $"{SelectedOccupant.ProcessName} 打开的文件 / 目录（{Handles.Count}）";

    public EjectHelperViewModel(IToolHost host)
    {
        _host = host;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = RefreshAsync(); };
        Devices.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DevicesHeaderText));
            OnPropertyChanged(nameof(HasDevices));
        };
        Occupants.CollectionChanged += (_, _) => OnPropertyChanged(nameof(OccupantsHeaderText));

        try
        {
            _notifier = new DeviceNotifier();
            _notifier.Changed += OnDeviceNotification;
        }
        catch (Exception ex)
        {
            // 老系统（Win10 1709 以前）没有 CM_Register_Notification：退回手动刷新
            _host.Log(EjectHelperToolModule.ToolTitle, "△ 设备到达 / 移除通知不可用，只能手动刷新：" + ex.Message);
        }
        _ = RefreshAsync();
    }

    /// <summary>视图脱离时退订通知、停掉扫描（AGENTS 约定：视图的 DetachedFromVisualTree 里调）。</summary>
    public void Detach()
    {
        if (_detached) return;
        _detached = true;
        _debounce.Stop();
        if (_notifier is not null)
        {
            _notifier.Changed -= OnDeviceNotification;
            _notifier.Dispose();
            _notifier = null;
        }
        _scanCts?.Cancel();
    }

    private void OnDeviceNotification()
    {
        // 回调在系统线程上：排到界面线程，并做 500ms 防抖（一次插拔会来好几条通知）
        Dispatcher.UIThread.Post(() =>
        {
            if (_detached) return;
            _debounce.Stop();
            _debounce.Start();
        });
    }

    private static string ScanKey(StorageDevice device) =>
        (device.EjectDeviceId ?? "") + "|" + string.Join(",", device.Volumes.Select(v => v.NtDevice));

    /// <summary>枚举设备（可覆写：无界面测试注入假设备）。</summary>
    protected virtual List<StorageDevice> ScanDevices() => DeviceScanner.Scan();

    /// <summary>查占用（可覆写：无界面测试注入假结果）。</summary>
    protected virtual HandleScanResult ScanHandles(StorageDevice device, CancellationToken ct) =>
        VolumeHandleScanner.Scan(device, ct);

    // ===== 列表 =====

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_detached) return;
        var selectedId = SelectedDevice?.Model.EjectDeviceId;
        List<StorageDevice> devices;
        try
        {
            devices = await Task.Run(ScanDevices);
        }
        catch (Exception ex)
        {
            StatusText = "枚举设备失败：" + ex.Message;
            _host.Log(EjectHelperToolModule.ToolTitle, "✘ 枚举设备失败：" + ex.Message);
            return;
        }
        if (_detached) return;

        _rebuilding = true;
        try
        {
            Devices.Clear();
            foreach (var d in devices) Devices.Add(new StorageDeviceViewModel { Model = d });
            // 尽量保持原来的选中；没有了就选第一个
            SelectedDevice = Devices.FirstOrDefault(d => d.Model.EjectDeviceId == selectedId) ?? Devices.FirstOrDefault();
        }
        finally
        {
            _rebuilding = false;
        }
        // 还是原来那个设备（比如无关的插拔通知）：右栏的占用原样留着，不重扫
        ApplySelection();
        StatusText = Devices.Count == 0
            ? "没有可弹出的设备——插上 U 盘 / 移动硬盘后会自动出现在这里。"
            : $"{Devices.Count} 个可弹出设备；选中一个，右边会显示谁在占用它。";
    }

    partial void OnSelectedDeviceChanged(StorageDeviceViewModel? value)
    {
        if (_rebuilding) return;
        ApplySelection();
    }

    /// <summary>让右栏与选中项对齐：没选 / 换了设备就清掉旧的占用并重扫；还是同一个设备就不动。</summary>
    private void ApplySelection()
    {
        SelectedOccupant = null;
        if (SelectedDevice is not { } device)
        {
            Occupants.Clear();
            OccupantSummary = "";
            _displayedKey = null;
            _scanCts?.Cancel();
            return;
        }
        if (_displayedKey == ScanKey(device.Model)) return;
        Occupants.Clear();
        Rescan(device);
    }

    partial void OnSelectedOccupantChanged(LockingProcessViewModel? value)
    {
        Handles.Clear();
        OnPropertyChanged(nameof(HandlesHeaderText));
        if (value is null) return;
        foreach (var h in value.Model.Handles) Handles.Add(new HandleHitViewModel { Model = h });
    }

    private void Rescan(StorageDeviceViewModel device)
    {
        // 列表正在重查：右栏的内容不再代表任何一个设备的占用结果
        _displayedKey = null;
        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        _ = ScanOccupantsAsync(device, _scanCts.Token);
    }

    private async Task ScanOccupantsAsync(StorageDeviceViewModel device, CancellationToken ct)
    {
        IsScanning = true;
        OccupantSummary = "正在查占用（扫描系统句柄表，通常几秒钟）…";
        try
        {
            var result = await Task.Run(() => ScanHandles(device.Model, ct), ct);
            if (_detached || ct.IsCancellationRequested || !ReferenceEquals(SelectedDevice, device)) return;

            Occupants.Clear();
            foreach (var p in result.Processes) Occupants.Add(new LockingProcessViewModel { Model = p });
            _displayedKey = ScanKey(device.Model);
            OccupantSummary = result.SummaryText;
            StatusText = result.TotalHandles == 0
                ? $"{device.Name}：没有进程打开着它上面的文件，可以弹出。"
                : $"{device.Name}：{result.Processes.Count} 个进程打开着 {result.TotalHandles} 个句柄。";
        }
        catch (OperationCanceledException)
        {
            // 换了设备 / 视图关了，不用管
        }
        catch (Exception ex)
        {
            if (_detached) return;
            OccupantSummary = "查占用失败：" + ex.Message;
            _host.Log(EjectHelperToolModule.ToolTitle, "✘ 查占用失败：" + ex.Message);
        }
        finally
        {
            if (!_detached && ReferenceEquals(SelectedDevice, device)) IsScanning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanScan))]
    private void Scan()
    {
        if (SelectedDevice is not { } device) return;
        Occupants.Clear();
        Rescan(device);
    }
    private bool CanScan() => SelectedDevice is not null && !IsBusy;

    // ===== 弹出 =====

    [RelayCommand(CanExecute = nameof(CanEject))]
    private async Task EjectAsync()
    {
        if (SelectedDevice is not { IsEjectable: true } device) return;
        ClearPending();
        IsBusy = true;
        StatusText = $"正在弹出 {device.Name}…";
        try
        {
            var result = await Task.Run(() => DeviceEjector.Eject(device.Model));
            _host.Log(EjectHelperToolModule.ToolTitle, (result.Ok ? "✔ " : "✘ ") + result.Message);
            StatusText = (result.Ok ? "✔ " : "✘ ") + result.Message
                + (result.Hint.Length > 0 ? " " + result.Hint : "")
                + (result.Detail.Length > 0 && result.Outcome == EjectOutcome.Vetoed ? $"（系统给的名字：{result.Detail}）" : "");

            // 弹出过程中别的程序可能已经把句柄放了：列表和占用都重新看一遍
            _scanCts?.Cancel();
            await RefreshAsync();
            if (result.Outcome != EjectOutcome.Success
                && SelectedDevice is { } still && still.Model.EjectDeviceId == device.Model.EjectDeviceId)
            {
                Occupants.Clear();
                Rescan(still);
            }
        }
        catch (Exception ex)
        {
            _host.Log(EjectHelperToolModule.ToolTitle, "✘ 弹出失败：" + ex.Message);
            StatusText = "✘ 弹出失败：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
    private bool CanEject() => SelectedDevice is { IsEjectable: true } && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenInExplorer()
    {
        if (SelectedDevice?.Model.Volumes.FirstOrDefault() is not { } volume) return;
        try
        {
            Process.Start(new ProcessStartInfo(volume.RootPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = "打开失败：" + ex.Message;
        }
    }
    private bool CanOpen() => SelectedDevice is { Model.Volumes.Count: > 0 } && !IsBusy;

    [RelayCommand]
    private void Elevate() => _host.ElevateRestart();

    // ===== 清理占用 =====

    private bool CanOperate() => SelectedOccupant is { IsCurrentProcess: false } && !IsBusy;

    private async Task AfterCleanupAsync(string message, bool ok)
    {
        _host.Log(EjectHelperToolModule.ToolTitle, (ok ? "✔ " : "✘ ") + message);
        StatusText = (ok ? "✔ " : "✘ ") + message;
        if (ok && SelectedDevice is { } device)
        {
            Occupants.Clear();
            Rescan(device);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task GracefulCloseAsync()
    {
        if (SelectedOccupant is not { IsExplorer: false } process) return;
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => OccupantActions.GracefulClose(process.Model));
            await AfterCleanupAsync(result.Message, result.Ok);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>两段式第一段：说明后果，等「确认继续」。</summary>
    [RelayCommand(CanExecute = nameof(CanOperate))]
    private void Kill()
    {
        if (SelectedOccupant is not { IsCurrentProcess: false } process) return;
        var captured = process;
        _pendingAction = async () =>
        {
            var result = await Task.Run(() => OccupantActions.Kill(captured.Model));
            await AfterCleanupAsync(result.Message, result.Ok);
        };
        PendingText = $"结束进程 {captured.DisplayName}（PID {captured.Pid}）？程序里没保存的内容会丢失。";
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private void ForceClose()
    {
        if (SelectedOccupant is not { IsCurrentProcess: false } process || SelectedDevice is not { } device) return;
        var captured = process;
        var capturedDevice = device;
        _pendingAction = async () =>
        {
            // 核对句柄时的名字查询可能挂住（见 VolumeHandleScanner）：最多等 15 秒
            var result = await Task.Run(() => OccupantActions.ForceCloseHandles(captured.Model, capturedDevice.Model))
                .WaitAsync(TimeSpan.FromSeconds(15));
            await AfterCleanupAsync(result.Message, result.Ok);
        };
        PendingText = $"强制关闭 {captured.DisplayName}（PID {captured.Pid}）打开这个设备的 {captured.Model.Handles.Count} 个句柄？"
            + "对方程序可能因此出错（正在读的文件会突然失效）。";
    }

    [RelayCommand]
    private void RestartExplorer()
    {
        _pendingAction = async () =>
        {
            var result = await Task.Run(OccupantActions.RestartExplorer);
            await AfterCleanupAsync(result.Message, result.Ok);
        };
        PendingText = "重启资源管理器？所有文件夹窗口会关闭，任务栏会闪一下。";
    }

    private bool CanConfirm() => HasPending && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        var action = _pendingAction;
        ClearPending();
        if (action is null) return;
        IsBusy = true;
        try
        {
            await action();
        }
        catch (TimeoutException)
        {
            StatusText = "✘ 操作超时：核对句柄时卡住了（极少数句柄的名字查询不会返回）。";
            _host.Log(EjectHelperToolModule.ToolTitle, "✘ 强制关闭句柄超时");
        }
        catch (Exception ex)
        {
            _host.Log(EjectHelperToolModule.ToolTitle, "✘ 操作失败：" + ex.Message);
            StatusText = "✘ 操作失败：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void CancelPending() => ClearPending();

    private void ClearPending()
    {
        _pendingAction = null;
        PendingText = "";
    }
}
