using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.Input;
using PlcScanner.Core.Models;
using PlcScanner.Core.Services;
using Toolkit.Shell;
using Toolkit.Shell.Storage;

namespace PlcScanner.Ui.ViewModels;

/// <summary>PLC IP 扫描主 VM：网卡选择 → 网段 → ARP 扫描 → 端口探测 → 结果表。
/// 扫描设置和上一次扫描的结果记在设置表里，重启后还在。</summary>
public partial class PlcScannerViewModel : ObservableObject
{
    private readonly IToolHost _host;
    private CancellationTokenSource? _cts;
    private readonly HashSet<uint> _localIps = [];
    private readonly ConcurrentDictionary<uint, DeviceItem> _found = new();

    /// <summary>要记住的扫描设置（设置表里的「plcscanner.settings」）。</summary>
    public sealed class ScanSettings
    {
        public bool ShowVirtual { get; set; }
        public string Ranges { get; set; } = "";
        public bool HideLocal { get; set; } = true;
        public bool ProbePorts { get; set; } = true;
        public string Ports { get; set; } = "23,21,102,502";

        /// <summary>上次选中的网卡（按显示文字找；网卡换了就退回第一块）。</summary>
        public string? Nic { get; set; }
    }

    /// <summary>保存下来的一台设备（上次扫描结果）。</summary>
    public sealed class SavedDevice
    {
        public uint IpNet { get; set; }
        public string Ip { get; set; } = "";
        public string Mac { get; set; } = "";
        public string Ports { get; set; } = "-";
        public string Note { get; set; } = "";
        public bool IsLocal { get; set; }
    }

    /// <summary>上一次扫描的结果（设置表里的「plcscanner.lastScan」）：重启后结果表还在，并注明是什么时候扫的。</summary>
    public sealed class LastScan
    {
        public DateTime Time { get; set; }
        public List<SavedDevice> Devices { get; set; } = [];
    }

    private const string SettingsKey = "plcscanner.settings";
    private const string LastScanKey = "plcscanner.lastScan";

    /// <summary>正在把保存的设置填回界面：这期间的变化不用再存一遍。</summary>
    private bool _restoring;

    public PlcScannerViewModel(IToolHost host)
    {
        _host = host;
        var saved = SettingsStore.Get<ScanSettings>(SettingsKey);
        _restoring = true;
        try
        {
            // ShowVirtual 决定网卡列表里有没有虚拟网卡：得在加载网卡之前恢复
            if (saved is not null) _showVirtual = saved.ShowVirtual;
            LoadNics();
            if (saved is not null)
            {
                RangesText = saved.Ranges ?? "";
                HideLocal = saved.HideLocal;
                ProbePorts = saved.ProbePorts;
                if (!string.IsNullOrWhiteSpace(saved.Ports)) PortsText = saved.Ports;
                if (saved.Nic is { } nicName && Nics.FirstOrDefault(n => n.Display == nicName) is { } nic) SelectedNic = nic;
            }
        }
        finally
        {
            _restoring = false;
        }
        RestoreLastScan();
    }

    private void SaveSettings()
    {
        if (_restoring) return;
        SettingsStore.Set(SettingsKey, new ScanSettings
        {
            ShowVirtual = ShowVirtual,
            Ranges = RangesText,
            HideLocal = HideLocal,
            ProbePorts = ProbePorts,
            Ports = PortsText,
            Nic = SelectedNic?.Display,
        });
    }

    /// <summary>把上一次扫描的结果填回结果表（重新扫描才会刷新）。</summary>
    private void RestoreLastScan()
    {
        if (SettingsStore.Get<LastScan>(LastScanKey) is not { } last) return;
        foreach (var d in last.Devices)
        {
            var item = new DeviceItem { IpNet = d.IpNet, Ip = d.Ip ?? "", Mac = d.Mac ?? "", IsLocal = d.IsLocal };
            item.Ports = string.IsNullOrEmpty(d.Ports) ? "-" : d.Ports;
            item.Note = d.Note ?? "";
            _found[d.IpNet] = item;
            if (!item.IsLocal || !HideLocal) Devices.Add(item);
        }
        if (Devices.Count > 0)
        {
            FoundCount = $"发现 {Devices.Count} 台";
            StatusText = $"显示的是上次（{last.Time:MM-dd HH:mm}）扫描的结果，点「开始扫描」获取最新情况";
        }
    }

    private void SaveLastScan()
    {
        SettingsStore.Set(LastScanKey, new LastScan
        {
            Time = DateTime.Now,
            Devices = _found.Values.Select(d => new SavedDevice
            {
                IpNet = d.IpNet, Ip = d.Ip, Mac = d.Mac, Ports = d.Ports, Note = d.Note, IsLocal = d.IsLocal,
            }).ToList(),
        });
    }

    // ---------- 网卡 ----------
    public ObservableCollection<NicEntry> Nics { get; } = [];

    [ObservableProperty]
    private NicEntry? _selectedNic;

    [ObservableProperty]
    private bool _showVirtual;

    [ObservableProperty]
    private string _nicIpsText = "";

    // ---------- 网段 / 端口 ----------
    [ObservableProperty]
    private string _rangesText = "";

    [ObservableProperty]
    private bool _hideLocal = true;

    [ObservableProperty]
    private bool _probePorts = true;

    [ObservableProperty]
    private string _portsText = "23,21,102,502";

    // ---------- 扫描状态 ----------
    [ObservableProperty]
    private bool _scanning;

    [ObservableProperty]
    private int _scanned;

    [ObservableProperty]
    private int _total;

    [ObservableProperty]
    private string _etaText = "";

    /// <summary>发现设备计数（实时）。</summary>
    [ObservableProperty]
    private string _foundCount = "";

    [ObservableProperty]
    private string _statusText = "就绪";

    public Avalonia.Controls.Window? Owner { get; set; }

    // ---------- 结果 ----------
    public ObservableCollection<DeviceItem> Devices { get; } = [];

    public void AddLog(string message) => _host.Log(PlcScannerToolModule.ToolTitle, message);

    // ---------- 命令 ----------

    [RelayCommand]
    private void RefreshNics() => LoadNics();

    // 扫描设置一变就记下来（下次打开还是这套）
    partial void OnShowVirtualChanged(bool value)
    {
        LoadNics();
        SaveSettings();
    }

    partial void OnSelectedNicChanged(NicEntry? value)
    {
        NicIpsText = value is null ? "" : ScanOrchestrator.NicIpsText(value);
        SaveSettings();
    }

    partial void OnRangesTextChanged(string value) => SaveSettings();
    partial void OnProbePortsChanged(bool value) => SaveSettings();
    partial void OnPortsTextChanged(string value) => SaveSettings();

    private void LoadNics()
    {
        var prev = SelectedNic?.Display;
        Nics.Clear();
        foreach (var nic in ScanOrchestrator.LoadNics(ShowVirtual)) Nics.Add(nic);
        SelectedNic = Nics.FirstOrDefault(n => n.Display == prev) ?? Nics.FirstOrDefault();
    }

    [RelayCommand]
    private void FillNicRanges()
    {
        if (SelectedNic is not { } nic) return;
        var lines = RangesText.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        foreach (var cidr in ScanOrchestrator.NicRangesToCidr(nic))
            if (!lines.Contains(cidr)) lines.Add(cidr);
        RangesText = string.Join(Environment.NewLine, lines);
    }

    [RelayCommand]
    private async Task StartScan()
    {
        if (Scanning) return;
        if (SelectedNic is not { } nic || nic.Ipv4s.Count == 0)
        {
            StatusText = "请先选择有 IPv4 地址的网卡";
            return;
        }

        var (ranges, errors) = ScanOrchestrator.ParseRanges(RangesText);
        if (ranges.Count == 0)
        {
            StatusText = "网段为空或全部无法解析" + (errors.Count > 0 ? $"：{errors[0]}" : "");
            return;
        }
        long total = ranges.Sum(r => ScanCore.AddressCount(r.First, r.Last));
        if (total > 8192)
        {
            StatusText = $"共 {total} 个地址，过大（>8192），请缩小网段";
            return;
        }
        var ports = ScanCore_ConcatPorts();

        _localIps.Clear();
        foreach (var ip in ScanOrchestrator.GetAllLocalIps()) _localIps.Add(ip);
        _found.Clear();
        Devices.Clear();
        FoundCount = "";
        Scanned = 0;
        Total = (int)total;
        Scanning = true;
        StatusText = "ARP 扫描中...";
        var cts = _cts = new CancellationTokenSource();
        var startedAt = Environment.TickCount64;

        var errNote = errors.Count > 0 ? $"（{errors.Count} 段解析失败已跳过）" : "";
        try
        {
            await ScanOrchestrator.ScanAsync(
                nic, ranges, ports, ProbePorts, cts.Token,
                onStatus: s => Dispatcher.UIThread.Post(() => StatusText = s),
                onProgress: (scanned, total2) => Dispatcher.UIThread.Post(() =>
                {
                    Scanned = Math.Min(scanned, Total);
                    if (scanned > 5 && scanned < Total)
                    {
                        long elapsed = Environment.TickCount64 - startedAt;
                        long remain = elapsed * (Total - scanned) / scanned / 1000;
                        EtaText = remain >= 60 ? $"~{remain / 60}分{remain % 60}秒" : $"~{remain}秒";
                    }
                }),
                onFound: item => Dispatcher.UIThread.Post(() =>
                {
                    _found[item.IpNet] = item;
                    if (!item.IsLocal || !HideLocal) Devices.Add(item);
                    FoundCount = $"发现 {Devices.Count} 台";
                }),
                onPortsDone: (ipNet, open) => Dispatcher.UIThread.Post(() =>
                {
                    if (_found.TryGetValue(ipNet, out var d))
                        d.ApplyPorts(open);
                }));

            if (errors.Count > 0) AddLog($"△ 扫描完成（{errNote}），发现 {_found.Count} 台设备。");
            else AddLog($"✔ 扫描完成，{_total} 个地址发现 {_found.Count} 台设备。");
        }
        finally
        {
            Scanning = false;
            EtaText = "";
            cts.Dispose();
            if (ReferenceEquals(_cts, cts)) _cts = null;
            // 扫完了（中途停止也算）就把结果记下来，重启后还能看到
            SaveLastScan();
        }
    }

    private int[] ScanCore_ConcatPorts() => ScanOrchestrator.ParsePorts(PortsText);

    [RelayCommand]
    private void StopScan()
    {
        try { _cts?.Cancel(); } catch { }
        StatusText = "正在停止...";
    }

    /// <summary>对单个设备用当前端口框的端口重新探测（扫描后补测/换端口再测）。</summary>
    [RelayCommand]
    private async Task ProbeDevice(DeviceItem item)
    {
        var ports = ScanOrchestrator.ParsePorts(PortsText);
        if (ports.Length == 0)
        {
            StatusText = "端口列表为空或无法解析";
            return;
        }
        item.Ports = "…";
        StatusText = $"正在探测 {item.Ip}（端口 {string.Join(",", ports)}）...";
        int[] open = await ScanCore.ProbePortsAsync(item.Ip, ports, 800, CancellationToken.None);
        item.ApplyPorts(open);
        var scNote = item.IsScDevice ? " → " + item.Note : "";
        StatusText = open.Length > 0
            ? $"{item.Ip}：开放 {string.Join(",", open)}{scNote}"
            : $"{item.Ip}：指定端口均未开放（可改端口框后再试，如 102/502/44818）";
    }

    [RelayCommand]
    private void ClearResults()
    {
        _found.Clear();
        Devices.Clear();
        // 保存下来的上次结果也一并清掉，免得重启后又冒出来
        SettingsStore.Set(LastScanKey, (LastScan?)null);
        FoundCount = "";
    }

    partial void OnHideLocalChanged(bool value)
    {
        Devices.Clear();
        foreach (var d in _found.Values)
            if (!d.IsLocal || !value) Devices.Add(d);
        SaveSettings();
    }

    /// <summary>双击行复制 IP。</summary>
    public async Task CopyIpAsync(DeviceItem item)
    {
        if (Owner is not { } owner) return;
        if (Avalonia.Controls.TopLevel.GetTopLevel(owner)?.Clipboard is not { } clip) return;
        await clip.SetTextAsync(item.Ip);
        StatusText = $"已复制 {item.Ip} 到剪贴板";
    }
}
