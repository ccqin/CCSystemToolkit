using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolkit.Shell.Mcp;

namespace Toolkit.App.ViewModels;

/// <summary>
/// 主页「MCP 服务」页签顶部状态条上的一个能力开关。
/// 开关状态持久化在能力自身（设置表 mcp.&lt;能力id&gt;.enabled，重启保持）；关掉后该能力的工具从网关清单移除。
/// </summary>
public partial class McpCapabilitySwitchViewModel : ObservableObject
{
    private readonly McpStatusBarViewModel _owner;

    public McpCapabilitySwitchViewModel(McpStatusBarViewModel owner, IMcpServiceDefinition service)
    {
        _owner = owner;
        Service = service;
    }

    public IMcpServiceDefinition Service { get; }

    /// <summary>能力标识（开关的 AutomationId 用：chk-mcp-{Id}）。</summary>
    public string Id => Service.Id;
    public string Name => Service.Name;
    public string Description => Service.Description;

    public bool Enabled
    {
        get => Service.Enabled;
        set
        {
            if (Service.Enabled == value) return;
            Service.SetEnabled(value);
            _owner.OnCapabilityToggled(this, value);
            OnPropertyChanged();
        }
    }

    /// <summary>能力状态可能被别处（设置弹窗）改过：重新读。</summary>
    public void Refresh() => OnPropertyChanged(nameof(Enabled));
}

/// <summary>
/// 标题栏上的 MCP 状态条：平时只显示运行状态；鼠标放上去（或点一下）弹出各能力的开关与网关启停。
/// 各工具页里原来那条状态行已去掉——端口与接入授权在标题栏「⚙ MCP」的设置弹窗里，状态条上不重复放设置按钮。
/// </summary>
public partial class McpStatusBarViewModel : ObservableObject
{
    /// <summary>状态条上的操作在统一日志里的来源名。</summary>
    public const string LogSource = "MCP 服务";

    private readonly MainViewModel _main;

    public ObservableCollection<McpCapabilitySwitchViewModel> Capabilities { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateButtonName))]
    private string _stateText = "○ 已停止";
    [ObservableProperty] private string _stateTag = "Stopped";

    /// <summary>网关没在跑。单独给一个属性：绑定里不能写 `McpStatus.!IsRunning`（路径中间不能取反，
    /// 写了编译能过、主窗口加载时抛「Expected end of expression」），只能用 `!` 开头。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    private bool _isRunning;

    public bool IsStopped => !IsRunning;

    /// <summary>状态按钮的自动化名称（「MCP 服务：● 运行中」），uia 读一个控件就知道状态。</summary>
    public string StateButtonName => $"MCP 服务：{StateText}";

    /// <summary>气泡里的明细：网关地址；没启动时为空（「已停止」+「启动服务」按钮已经说清楚了）。
    /// 不放调用次数（在「MCP 设置」弹窗里有）。</summary>
    [ObservableProperty] private string _statusDetail = "";

    public McpStatusBarViewModel(MainViewModel main)
    {
        _main = main;
        foreach (var s in McpServiceRegistry.All) Capabilities.Add(new McpCapabilitySwitchViewModel(this, s));
        // 网关启停、能力开关、每次工具调用都可能从别的线程来：统一切回界面线程刷新
        McpGatewayRuntime.Instance.StateChanged += OnStateChanged;
        foreach (var s in McpServiceRegistry.All) s.StateChanged += OnStateChanged;
        Refresh();
    }

    private void OnStateChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        var gateway = McpGatewayRuntime.Instance;
        IsRunning = gateway.IsRunning;
        StateText = IsRunning ? "● 运行中" : "○ 已停止";
        StateTag = IsRunning ? "Running" : "Stopped";
        StatusDetail = IsRunning ? gateway.EndpointUrl : "";
        foreach (var c in Capabilities) c.Refresh();
    }

    /// <summary>能力开关拨动后写一条统一日志（状态本身的持久化在能力里）。</summary>
    internal void OnCapabilityToggled(McpCapabilitySwitchViewModel capability, bool enabled) =>
        _main.Log(LogSource, enabled
            ? $"✔ 已启用「{capability.Name}」的 MCP 工具"
            : $"已停用「{capability.Name}」的 MCP 工具（网关与其他能力不受影响）");

    [RelayCommand]
    private void StartGateway()
    {
        try
        {
            McpGatewayRuntime.Instance.Start();
            var enabled = Capabilities.Where(c => c.Enabled).Select(c => c.Name).ToList();
            _main.Log(LogSource, $"✔ MCP 网关已启动：{McpGatewayRuntime.Instance.EndpointUrl}"
                + (enabled.Count > 0 ? $"（已启用的能力：{string.Join("、", enabled)}）" : "（还没有启用任何能力，请打开能力开关）"));
        }
        catch (Exception ex)
        {
            _main.Log(LogSource, "✘ MCP 网关启动失败：" + ex.Message);
        }
        Refresh();
    }

    [RelayCommand]
    private void StopGateway()
    {
        McpGatewayRuntime.Instance.Stop();
        _main.Log(LogSource, "MCP 网关已停止（所有 MCP 工具不可用）");
        Refresh();
    }
}
