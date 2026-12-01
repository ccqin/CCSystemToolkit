using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelnetMcpTool.Core;
using Toolkit.Shell;

namespace TelnetMcpTool.Ui.ViewModels;

/// <summary>视图 XAML 用的小转换器。</summary>
public static class Converters
{
    public static readonly FuncValueConverter<int, bool> CountIsZero = new(c => c == 0);
    public static readonly FuncValueConverter<string?, bool> StringNotNullOrEmpty = new(s => !string.IsNullOrEmpty(s));
}

/// <summary>监控行 VM。</summary>
public partial class TelnetItemViewModel : ObservableObject
{
    public required TelnetTrafficItem Model { get; init; }

    public string TimeText => Model.TimeText;

    /// <summary>方向标识（样式选择器按 Tag 着色）。</summary>
    public string Tag => Model.Direction.ToString();

    public string DirectionText => Model.Direction switch
    {
        TelnetDirection.AiToHost => "AI→远端",
        TelnetDirection.ManualToHost => "手动→远端",
        TelnetDirection.FromHost => "远端→返回",
        TelnetDirection.Info => "系统",
        TelnetDirection.AiCall => "AI调用",
        TelnetDirection.Error => "错误",
        _ => "",
    };

    [ObservableProperty] private string _displayText = "";

    public void Refresh(bool hex) => DisplayText =
        Model.Data is { } line ? (hex ? TelnetText.ToHex(line) : line) : Model.Message;
}

/// <summary>
/// telnet MCP 工具主 VM：连接参数与开关、收发监控列表、手动发送。
/// 运行时由 TelnetMcpRuntime 单例承载，切换视图不中断；参数记在设置表（密码不落库）。
/// </summary>
public partial class TelnetMcpViewModel : ObservableObject
{
    private const int MaxItems = 1000;
    private readonly IToolHost _host;
    private readonly TelnetMcpRuntime _rt = TelnetMcpRuntime.Instance;
    private bool _detached;

    public static readonly IReadOnlyList<string> Encodings = ["UTF-8", "GBK"];

    /// <summary>宿主窗口（剪贴板用，视图注入）。</summary>
    public Window? Owner { get; set; }

    /// <summary>要记住的连接参数与显示偏好（设置表里，重启保持；密码不保存——隐私不进数据库）。</summary>
    public sealed class TelnetParams
    {
        public string? Host { get; set; }
        public int Port { get; set; }
        public string? Username { get; set; }
        public int EncodingIndex { get; set; }
        public bool HexMode { get; set; }
        public bool ManualHex { get; set; }
        public bool AppendNewline { get; set; } = true;
    }

    private const string ParamsSettingKey = "telnetmcp.params";

    /// <summary>正在把保存的参数填回界面：这期间的变化不用再存一遍（AGENTS 踩坑 27）。</summary>
    private bool _restoringParams;

    public TelnetMcpViewModel(IToolHost host)
    {
        _host = host;
        FilteredItems = new DataGridCollectionView(Items) { Filter = FilterItem };

        // 恢复保存的参数（先恢复、再订阅变化——防初始化触发保存把真值覆盖）
        _restoringParams = true;
        try
        {
            var saved = Toolkit.Shell.Storage.SettingsStore.Get<TelnetParams>(ParamsSettingKey) ?? new TelnetParams();
            _hostInput = saved.Host ?? "";
            _portInput = saved.Port > 0 ? saved.Port.ToString() : "23";
            _usernameInput = saved.Username ?? "";
            _encodingIndex = Math.Clamp(saved.EncodingIndex, 0, Encodings.Count - 1);
            _hexMode = saved.HexMode;
            _manualHex = saved.ManualHex;
            _appendNewline = saved.AppendNewline;
        }
        finally
        {
            _restoringParams = false;
        }

        foreach (var item in _rt.Snapshot())
            Items.Add(new TelnetItemViewModel { Model = item });
        RefreshItems();
        RefreshStatus();
        _rt.Traffic += OnTraffic;
        _rt.StateChanged += OnStateChanged;
        Toolkit.Shell.Mcp.McpGatewayRuntime.Instance.StateChanged += OnStateChanged;
        _rt.Client.ConnectionChanged += OnConnectionChanged;
    }

    /// <summary>视图脱离时退订（运行时后台继续）。</summary>
    public void Detach()
    {
        if (_detached) return;
        _detached = true;
        _rt.Traffic -= OnTraffic;
        _rt.StateChanged -= OnStateChanged;
        Toolkit.Shell.Mcp.McpGatewayRuntime.Instance.StateChanged -= OnStateChanged;
        _rt.Client.ConnectionChanged -= OnConnectionChanged;
    }

    private void SaveParams()
    {
        if (_restoringParams) return;
        Toolkit.Shell.Storage.SettingsStore.Set(ParamsSettingKey, new TelnetParams
        {
            Host = HostInput,
            Port = int.TryParse(PortInput, out var p) ? p : 23,
            Username = UsernameInput,
            EncodingIndex = EncodingIndex,
            HexMode = HexMode,
            ManualHex = ManualHex,
            AppendNewline = AppendNewline,
        });
    }

    // ===== 连接参数 =====

    [ObservableProperty] private string _hostInput = "";
    [ObservableProperty] private string _portInput = "23";
    [ObservableProperty] private string _usernameInput = "";
    [ObservableProperty] private string _passwordInput = "";   // 不持久化（隐私不进数据库）
    [ObservableProperty] private int _encodingIndex;

    partial void OnHostInputChanged(string value) => SaveParams();
    partial void OnPortInputChanged(string value) => SaveParams();
    partial void OnUsernameInputChanged(string value) => SaveParams();
    partial void OnEncodingIndexChanged(int value) => SaveParams();

    [ObservableProperty] private bool _connected;
    [ObservableProperty] private string _connStatusText = "未连接";

    private void OnConnectionChanged(bool connected)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Connected = connected;
            ConnStatusText = connected ? $"已连接 {_rt.Client.Host}:{_rt.Client.Port}" : "未连接";
            RefreshStatus();
        });
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (string.IsNullOrWhiteSpace(HostInput))
        {
            _host.Log(TelnetMcpToolModule.ToolTitle, "△ 请先填写主机地址");
            return;
        }
        var port = int.TryParse(PortInput, out var p) && p is >= 1 and <= 65535 ? p : 23;
        var encoding = EncodingIndex == 1 ? "gbk" : "utf-8";
        try
        {
            await _rt.Client.ConnectAsync(HostInput.Trim(), port, encoding, 0, 10000);
            _host.Log(TelnetMcpToolModule.ToolTitle, $"✔ 已连接 {HostInput.Trim()}:{port}（{encoding.ToUpperInvariant()}）");
            // 手动连接也做自动登录（给了用户名时）
            if (!string.IsNullOrEmpty(UsernameInput))
            {
                var (text, hit) = _rt.Client.WaitUntil("ogin", 8000, false);
                if (hit)
                {
                    _rt.Client.Send(UsernameInput + "\r\n", TelnetDirection.ManualToHost);
                    _rt.RaiseInfo($"自动登录：已发送用户名 {UsernameInput}");
                    if (!string.IsNullOrEmpty(PasswordInput) && _rt.Client.WaitUntil("assword", 8000, false).Matched)
                    {
                        _rt.Client.Send(PasswordInput + "\r\n", TelnetDirection.ManualToHost);
                        _rt.RaiseInfo("自动登录：已发送密码（内容不记录）");
                    }
                    _ = _rt.Client.WaitUntil("\u0001", 1000, true);
                }
            }
        }
        catch (Exception ex)
        {
            _host.Log(TelnetMcpToolModule.ToolTitle, "✘ " + ex.Message);
            _rt.RaiseError(ex.Message);
        }
        RefreshStatus();
    }

    [RelayCommand]
    private void Disconnect()
    {
        if (!_rt.Client.IsConnected)
        {
            _host.Log(TelnetMcpToolModule.ToolTitle, "△ 未连接");
            return;
        }
        _rt.Client.Disconnect();
        _host.Log(TelnetMcpToolModule.ToolTitle, "已断开连接");
        RefreshStatus();
    }

    // ===== 收发监控 =====

    public ObservableCollection<TelnetItemViewModel> Items { get; } = [];

    public DataGridCollectionView FilteredItems { get; }

    public ObservableCollection<TelnetItemViewModel> SelectedItems { get; } = [];

    [ObservableProperty] private bool _hexMode;
    [ObservableProperty] private bool _autoScroll = true;
    [ObservableProperty] private string _statsText = "";

    public event Action<TelnetItemViewModel>? ItemAdded;

    // ===== 方向过滤标签 =====

    [ObservableProperty] private bool _filterAll = true;
    [ObservableProperty] private bool _filterFromHost = true;
    [ObservableProperty] private bool _filterAiToHost = true;
    [ObservableProperty] private bool _filterAiCall = true;
    [ObservableProperty] private bool _filterManualToHost = true;
    [ObservableProperty] private bool _filterInfo = true;
    [ObservableProperty] private bool _filterError = true;

    private bool _syncingFilters;

    partial void OnHexModeChanged(bool value)
    {
        SaveParams();
        RefreshItems();
    }

    partial void OnManualHexChanged(bool value) => SaveParams();
    partial void OnAppendNewlineChanged(bool value) => SaveParams();

    partial void OnFilterAllChanged(bool value)
    {
        if (_syncingFilters) return;
        _syncingFilters = true;
        FilterFromHost = FilterAiToHost = FilterAiCall = FilterManualToHost = FilterInfo = FilterError = value;
        _syncingFilters = false;
        FilteredItems.Refresh();
    }

    partial void OnFilterFromHostChanged(bool value) => FilterFlagChanged();
    partial void OnFilterAiToHostChanged(bool value) => FilterFlagChanged();
    partial void OnFilterAiCallChanged(bool value) => FilterFlagChanged();
    partial void OnFilterManualToHostChanged(bool value) => FilterFlagChanged();
    partial void OnFilterInfoChanged(bool value) => FilterFlagChanged();
    partial void OnFilterErrorChanged(bool value) => FilterFlagChanged();

    private void FilterFlagChanged()
    {
        if (_syncingFilters) return;
        var all = FilterFromHost && FilterAiToHost && FilterAiCall && FilterManualToHost && FilterInfo && FilterError;
        if (FilterAll != all)
        {
            _syncingFilters = true;
            FilterAll = all;
            _syncingFilters = false;
        }
        FilteredItems.Refresh();
    }

    private bool FilterItem(object obj) => obj is not TelnetItemViewModel vm || vm.Model.Direction switch
    {
        TelnetDirection.FromHost => FilterFromHost,
        TelnetDirection.AiToHost => FilterAiToHost,
        TelnetDirection.AiCall => FilterAiCall,
        TelnetDirection.ManualToHost => FilterManualToHost,
        TelnetDirection.Info => FilterInfo,
        TelnetDirection.Error => FilterError,
        _ => true,
    };

    [RelayCommand]
    private void ClearLog()
    {
        Items.Clear();
        _rt.ClearHistory();
        RefreshStatus();
    }

    [RelayCommand]
    private async Task CopyAllLog()
    {
        if (Items.Count == 0)
        {
            _host.Log(TelnetMcpToolModule.ToolTitle, "△ 监控列表为空");
            return;
        }
        if (Owner is not { } owner) return;
        if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clip) return;
        var sb = new StringBuilder();
        foreach (var item in Items)
            sb.Append(item.TimeText).Append('\t').Append(item.DirectionText).Append('\t').AppendLine(item.DisplayText);
        await clip.SetTextAsync(sb.ToString());
        _host.Log(TelnetMcpToolModule.ToolTitle, $"✔ 已复制 {Items.Count} 条记录");
    }

    [RelayCommand]
    private async Task CopySelected()
    {
        if (SelectedItems.Count == 0)
        {
            _host.Log(TelnetMcpToolModule.ToolTitle, "△ 没有选中的行");
            return;
        }
        if (Owner is not { } owner) return;
        if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clip) return;
        var sb = new StringBuilder();
        foreach (var item in SelectedItems)
            sb.Append(item.TimeText).Append('\t').Append(item.DirectionText).Append('\t').AppendLine(item.DisplayText);
        await clip.SetTextAsync(sb.ToString());
        _host.Log(TelnetMcpToolModule.ToolTitle, $"✔ 已复制 {SelectedItems.Count} 条选中记录");
    }

    // ===== 手动发送 =====

    [ObservableProperty] private string _manualText = "";
    [ObservableProperty] private bool _manualHex;
    [ObservableProperty] private bool _appendNewline = true;

    [RelayCommand]
    private void ManualSend()
    {
        var text = ManualText;
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var payload = ManualHex
                ? TelnetMcpTool.Core.TelnetText.ToHex(TelnetMcpTool.Core.TelnetText.Unescape(text)) // HEX 预览意义不大，telnet 是文本协议：按转义还原后发
                : TelnetMcpTool.Core.TelnetText.Unescape(text);
            if (AppendNewline && !payload.EndsWith('\r') && !payload.EndsWith('\n'))
                payload += "\r\n";
            _rt.Client.Send(payload, TelnetDirection.ManualToHost);
            ManualText = "";
        }
        catch (Exception ex)
        {
            _host.Log(TelnetMcpToolModule.ToolTitle, "✘ " + ex.Message);
            _rt.RaiseError(ex.Message);
        }
    }

    // ===== MCP 服务状态（聚合网关） =====

    [ObservableProperty] private bool _mcpRunning;
    [ObservableProperty] private string _mcpStatusText = "未启动";
    [ObservableProperty] private string _mcpUrl = "";
    public string McpStateTag => McpRunning ? "Running" : "Stopped";

    [RelayCommand]
    private void StartMcp()
    {
        try
        {
            Toolkit.Shell.Mcp.McpGatewayRuntime.Instance.Start();
            _rt.SetEnabled(true);
            _host.Log(TelnetMcpToolModule.ToolTitle,
                $"✔ MCP 网关已启动：{Toolkit.Shell.Mcp.McpGatewayRuntime.Instance.EndpointUrl}（telnet 工具已启用）");
        }
        catch (Exception ex)
        {
            _host.Log(TelnetMcpToolModule.ToolTitle, "✘ " + ex.Message);
            _rt.RaiseError(ex.Message);
        }
        RefreshStatus();
    }

    [RelayCommand]
    private void StopMcp()
    {
        _rt.SetEnabled(false);
        _host.Log(TelnetMcpToolModule.ToolTitle, "telnet 工具已停用（网关与其他工具不受影响，整体启停在顶栏「MCP 服务」）");
        RefreshStatus();
    }

    [RelayCommand]
    private void OpenMcpSettings() => _host.ShowMcpSettings();

    // ===== 事件与状态 =====

    private void OnTraffic(TelnetTrafficItem item)
    {
        if (_detached) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_detached) return;
            var vm = new TelnetItemViewModel { Model = item };
            vm.Refresh(HexMode);
            Items.Add(vm);
            while (Items.Count > MaxItems) Items.RemoveAt(0);
            RefreshStatus();
            if (AutoScroll) ItemAdded?.Invoke(vm);
        });
    }

    private void OnStateChanged()
    {
        if (_detached) return;
        Dispatcher.UIThread.Post(RefreshStatus);
    }

    private void RefreshItems()
    {
        foreach (var item in Items) item.Refresh(HexMode);
    }

    private void RefreshStatus()
    {
        var gateway = Toolkit.Shell.Mcp.McpGatewayRuntime.Instance;
        McpRunning = gateway.IsRunning && _rt.Enabled;
        McpStatusText = !gateway.IsRunning ? "未启动" : _rt.Enabled ? "运行中" : "已停用";
        McpUrl = gateway.IsRunning ? gateway.EndpointUrl : "";
        OnPropertyChanged(nameof(McpStateTag));
        ConnStatusText = _rt.Client.IsConnected ? $"已连接 {_rt.Client.Host}:{_rt.Client.Port}" : "未连接";
        Connected = _rt.Client.IsConnected;
        StatsText = $"共 {Items.Count} 条 · 接收 {Items.Count(i => i.Model.Direction == TelnetDirection.FromHost)} 行";
    }
}
