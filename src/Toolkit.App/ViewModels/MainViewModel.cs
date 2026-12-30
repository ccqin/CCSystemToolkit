using System.Collections.ObjectModel;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetRouteList.Core.Services;
using Toolkit.App.Services;
using Toolkit.App.Views;
using Toolkit.Shell;
using Toolkit.Shell.Storage;

namespace Toolkit.App.ViewModels;

/// <summary>卡片描述按宽度预算截断（中英文宽度不同：全角≈1 单位、半角≈0.5-0.6 单位）。</summary>
internal static class CardTextUtil
{
    private const double UnitsPerLine = 20.0;   // 卡片内容宽约 282px / 全角字宽约 14px

    internal static string Truncate(string text, double lines)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var budget = UnitsPerLine * lines - 1.0;   // 预留省略号宽度
        double acc = 0;
        for (var i = 0; i < text.Length; i++)
        {
            acc += Width(text[i]);
            if (acc > budget) return text[..i].TrimEnd() + "…";
        }
        return text;
    }

    private static double Width(char c)
    {
        if (c >= 0x2E80) return 1.0;                                    // CJK/全角
        if (char.IsUpper(c) || char.IsDigit(c)) return 0.62;            // 大写/数字
        if (char.IsLower(c)) return 0.52;                               // 小写
        if (c == ' ') return 0.30;                                      // 空格
        return 0.45;                                                    // 半角标点等
    }
}

/// <summary>主页工具卡片 ViewModel（Module 为 null 表示"更多工具开发中"占位卡）。</summary>
public partial class ToolCardViewModel : ObservableObject
{
    private readonly ToolModule? _module;
    private readonly MainViewModel _main;
    private Bitmap? _bgImage;   // 当前背景图位图（换肤时释放旧的）

    public ToolCardViewModel(ToolModule? module, MainViewModel main)
    {
        _module = module;
        _main = main;
    }

    public ToolModule? Module => _module;
    public bool Enabled => _module is not null;

    /// <summary>外观配置的持久化键（工具 Id；占位卡用固定键）。</summary>
    public string Key => _module?.Id ?? MainViewModel.PlaceholderKey;
    public string Glyph => _module?.Glyph ?? "🧩";
    public string Title => _module?.Title ?? "更多工具开发中";
    public string Description => _module?.Description ?? "工具集会持续集成更多系统管理工具。";

    /// <summary>卡片显示用描述：按内容宽度预算截断到约 3.5 行（中文全角=1 单位、半角≈0.5-0.6），
    /// 第 4 行只填半行宽度，右下留白给"进入 →"，避免文字与按钮重叠。完整描述见 ToolTip。</summary>
    public string DisplayDescription => CardTextUtil.Truncate(Description, lines: 3.45);

    /// <summary>卡片默认背景色（未自定义时使用）。</summary>
    public const string DefaultCardColor = "#2E9E68";

    /// <summary>卡片背景（颜色或图片画刷；null = 默认绿色）。</summary>
    [ObservableProperty]
    private IBrush? _cardBackground;

    /// <summary>是否设置了自定义背景（决定文字用白色还是主题前景色，见 App.axaml 样式）。</summary>
    [ObservableProperty]
    private bool _hasCustomBackground;

    /// <summary>是否处于图片背景模式（叠加半透明遮罩保证文字可读）。</summary>
    [ObservableProperty]
    private bool _hasImageBackground;

    [RelayCommand]
    private void Open()
    {
        if (_module is { } m) _main.OpenTool(m);
    }

    /// <summary>按持久化配置刷新卡片外观（null = 恢复主题默认）。</summary>
    public void RefreshAppearance(CardAppearance? appearance)
    {
        _bgImage?.Dispose();
        _bgImage = null;
        switch (appearance?.Kind)
        {
            case CardAppearanceKind.Color when appearance.Color is { } hex:
                CardBackground = new SolidColorBrush(Color.Parse(hex));
                HasCustomBackground = true;
                HasImageBackground = false;
                break;
            case CardAppearanceKind.Image when appearance.ImagePath is { } path && File.Exists(path):
                _bgImage = new Bitmap(path);
                CardBackground = new ImageBrush(_bgImage) { Stretch = Stretch.UniformToFill };
                HasCustomBackground = true;
                HasImageBackground = true;
                break;
            default:
                // 默认绿色底 + 白字（用户要求；同时保证背景层 Border 始终可命中）
                CardBackground = new SolidColorBrush(Color.Parse(DefaultCardColor));
                HasCustomBackground = true;
                HasImageBackground = false;
                break;
        }
    }

    /// <summary>设为预设/自定义纯色背景。</summary>
    [RelayCommand]
    private void SetColor(string hex) =>
        _main.SetCardAppearance(Key, new CardAppearance { Kind = CardAppearanceKind.Color, Color = hex });

    /// <summary>打开取色对话框自定义颜色。</summary>
    [RelayCommand]
    private async Task CustomColor()
    {
        try
        {
            var current = CardBackground as SolidColorBrush;
            if (await CardColorWindow.PickAsync(current?.Color) is { } picked)
                SetColor(picked.ToString());   // Color.ToString() = "#AARRGGBB"，Color.Parse 可直接解析
        }
        catch (Exception ex)
        {
            _main.Log("系统", $"✘ 打开取色对话框失败：{ex.Message}");
        }
    }

    /// <summary>选择本地图片作为背景（复制到用户目录，原图移动不影响显示）。</summary>
    [RelayCommand]
    private async Task PickImage()
    {
        try
        {
            if (AppDialogs.Owner is not { } owner) return;
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择卡片背景图片",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("图片") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"] },
                ],
            });
            if (files.Count == 0) return;

            await using var src = await files[0].OpenReadAsync();
            var path = CardAppearanceStore.SaveImage(Key, src, Path.GetExtension(files[0].Name));
            _main.SetCardAppearance(Key, new CardAppearance { Kind = CardAppearanceKind.Image, ImagePath = path });
        }
        catch (Exception ex)
        {
            _main.Log("系统", $"✘ 设置卡片背景图片失败：{ex.Message}");
        }
    }

    /// <summary>恢复主题默认外观。</summary>
    [RelayCommand]
    private void ResetAppearance() => _main.SetCardAppearance(Key, null);
}

/// <summary>
/// 宿主主窗口 ViewModel：主页卡片导航、工具切换、全局权限状态与提权。
/// 实现 <see cref="IToolHost"/>，作为宿主能力注入各工具模块。
/// </summary>
public partial class MainViewModel : ObservableObject, IToolHost
{
    private HomeView _home = null!;
    private string _activeToolTitle = "";
    private Dictionary<string, CardAppearance> _cardAppearances = [];

    /// <summary>占位卡（"更多工具开发中"）外观配置的持久化键。</summary>
    public const string PlaceholderKey = "placeholder";

    /// <summary>全部卡片（按注册顺序）。卡片背景设置按 Key 在这里找，和页签分组无关。</summary>
    public ObservableCollection<ToolCardViewModel> Cards { get; } = [];

    /// <summary>主页的页签：一个 <see cref="ToolGroup"/> 一个，只放有卡片的分组，顺序按枚举。</summary>
    public ObservableCollection<HomeTabViewModel> HomeTabs { get; } = [];

    /// <summary>当前页签。主页视图实例一直复用，从工具返回时还停在离开前的页签。</summary>
    [ObservableProperty]
    private HomeTabViewModel? _selectedHomeTab;

    /// <summary>
    /// 标题栏上的 MCP 状态条：状态文字、能力开关、网关启停。跟主窗口一样长命，
    /// 进没进工具页、停没停在 MCP 页签都照常刷新（各工具页里不再放状态行）。
    /// </summary>
    [ObservableProperty]
    private McpStatusBarViewModel? _mcpStatus;

    /// <summary>关闭按钮 ✕ 的行为记在设置表里的键：true = 最小化到托盘，false = 退出程序。</summary>
    public const string CloseToTrayKey = "closeToTray";

    /// <summary>
    /// 点关闭按钮 ✕ 是藏到托盘还是退出程序（默认藏到托盘）。字段初始化时读的就是保存的值，
    /// 之后只有用户拨开关才会写回——不存在「恢复之前先触发保存」的窗口（踩坑 27）。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloseButtonTip))]
    private bool _closeToTray = SettingsStore.Get(CloseToTrayKey, true);

    /// <summary>关闭按钮的提示与自动化名称，跟着设置走。</summary>
    public string CloseButtonTip => CloseToTray ? "最小化到托盘" : "退出程序";

    partial void OnCloseToTrayChanged(bool value) => SettingsStore.Set(CloseToTrayKey, value);

    /// <summary>
    /// 启动时的自动动作（自动启动 MCP 网关）的总开关。无界面测试台把它关掉——那里不该真的去监听端口。
    /// </summary>
    public static bool LaunchAutomationEnabled { get; set; } = true;

    // ===== 程序设置里的其余几项。都是字段初始化时读保存的值，之后只有用户拨开关才写回（踩坑 27） =====

    /// <summary>「启动程序时自动启动 MCP 网关」记在设置表里的键。默认开：程序常驻托盘，AI 客户端随时能连。</summary>
    public const string McpAutoStartKey = "mcpAutoStart";

    [ObservableProperty] private bool _mcpAutoStart = SettingsStore.Get(McpAutoStartKey, true);

    partial void OnMcpAutoStartChanged(bool value)
    {
        SettingsStore.Set(McpAutoStartKey, value);
        Log(SystemSource, value
            ? "已开启：启动程序时自动启动 MCP 网关"
            : "已关闭：启动程序时不再自动启动 MCP 网关");
    }

    /// <summary>「开机自动启动」的开关状态记在设置表里的键（以注册表里的启动项为准，这个只是上次的选择）。</summary>
    public const string AutoStartKey = "autoStart";

    /// <summary>「启动后直接藏到托盘」记在设置表里的键（只对开机自动启动生效）。</summary>
    public const string StartInTrayKey = "startInTray";

    /// <summary>开关状态以注册表里的启动项为准：用户在任务管理器里删掉了，这里下次启动就是关的。</summary>
    [ObservableProperty]
    private bool _autoStartWithWindows = OperatingSystem.IsWindows() && AutoStart.IsEnabled();

    [ObservableProperty]
    private bool _startInTray = SettingsStore.Get(StartInTrayKey, true);

    private bool _applyingAutoStart;

    // 两个开关任何一个变了都重新写一遍启动项（「直接藏到托盘」写在启动命令的参数里）
    partial void OnAutoStartWithWindowsChanged(bool value) => ApplyAutoStart();
    partial void OnStartInTrayChanged(bool value) => ApplyAutoStart();

    /// <summary>
    /// 把开关写进当前用户的启动项。写不进去就记日志，并把开关退回系统里的真实状态——
    /// 别让开关显示「开着」而系统里其实没有。
    /// </summary>
    private void ApplyAutoStart()
    {
        if (_applyingAutoStart) return;
        _applyingAutoStart = true;
        try
        {
            if (OperatingSystem.IsWindows()) AutoStart.Set(AutoStartWithWindows, StartInTray);
            SettingsStore.Set(AutoStartKey, AutoStartWithWindows);
            SettingsStore.Set(StartInTrayKey, StartInTray);
            if (AutoStartWithWindows)
                Log(SystemSource, "✔ 已开启开机自动启动" + (StartInTray ? "（启动后直接藏到托盘）" : "") + "：写入当前用户的启动项");
            else
                Log(SystemSource, "已关闭开机自动启动：从启动项里移除");
        }
        catch (Exception ex)
        {
            Log(SystemSource, "✘ 设置开机自动启动失败：" + ex.Message);
            var actual = OperatingSystem.IsWindows() && AutoStart.IsEnabled();
            if (actual != AutoStartWithWindows) AutoStartWithWindows = actual;
        }
        finally
        {
            _applyingAutoStart = false;
        }
    }

    /// <summary>各页签的图标与标题。没列在这里的分组用枚举名兜底，页签照样出现。</summary>
    private static readonly Dictionary<ToolGroup, (string Glyph, string Title)> TabTitles = new()
    {
        [ToolGroup.System] = ("🛠", "系统管理"),
        [ToolGroup.Dev] = ("💻", "开发工具"),
        [ToolGroup.Ai] = ("🤖", "AI 工具"),
        [ToolGroup.Mcp] = ("🔌", "MCP 服务"),
    };

    private static HomeTabViewModel CreateTab(ToolGroup group)
    {
        var (glyph, title) = TabTitles.TryGetValue(group, out var t) ? t : ("📋", group.ToString());
        return new HomeTabViewModel
        {
            Group = group,
            TabId = "tab-home-" + group.ToString().ToLowerInvariant(),
            Glyph = glyph,
            Title = title,
        };
    }

    /// <summary>当前内容：主页卡片墙或某个工具的根视图。</summary>
    [ObservableProperty]
    private Control? _currentView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    private bool _isHome = true;

    public string HeaderTitle => IsHome ? "乱七八糟工具箱" : _activeToolTitle;

    public bool IsElevated { get; } = ElevationHelper.IsElevated();

    public string PrivilegeText => IsElevated
        ? "管理员 · 完整功能可用"
        : "普通权限 · 部分功能只读";
    public string PrivilegeColor => IsElevated ? "#107C10" : "#D13438";

    [ObservableProperty]
    private string _statusText = "就绪。点击工具卡片开始使用。";

    /// <summary>统一日志：所有工具经 IToolHost.Log 归集到这里，主页展示（最新在前）。</summary>
    public ObservableCollection<ToolLogEntry> Logs { get; } = [];

    private const int MaxLogEntries = 500;
    private const string SystemSource = "系统";

    string IToolHost.StatusText
    {
        get => StatusText;
        set => StatusText = value;
    }

    /// <summary>注册工具清单并注入主页视图（App 启动时调用一次）；按分组建页签，同时恢复各卡片的自定义背景。</summary>
    public void InitializeTools(IReadOnlyList<ToolModule> tools, HomeView home)
    {
        _home = home;
        _cardAppearances = CardAppearanceStore.Load();

        // 以前做过的操作重启后还能看到：把库里最近的日志读回界面（和运行时一样最新在前）
        foreach (var entry in LogHistoryStore.LoadRecent(MaxLogEntries)) Logs.Add(entry);

        // 上次选的主题
        SetTheme(Math.Clamp(SettingsStore.Get(ThemeSettingKey, 0), 0, 2));

        // 先把每个分组对应的页签都建出来，卡片按模块声明的分组放进去
        var tabs = Enum.GetValues<ToolGroup>().ToDictionary(g => g, CreateTab);

        foreach (var t in tools)
        {
            var card = new ToolCardViewModel(t, this);
            if (_cardAppearances.TryGetValue(t.Id, out var a)) card.RefreshAppearance(a);
            Cards.Add(card);
            tabs[t.Group].Cards.Add(card);
        }

        var placeholder = new ToolCardViewModel(null, this);
        if (_cardAppearances.TryGetValue(PlaceholderKey, out var pa)) placeholder.RefreshAppearance(pa);
        Cards.Add(placeholder);   // 占位卡
        tabs[ToolGroup.System].Cards.Add(placeholder);

        // 标题栏的 MCP 状态条。到这一步各模块的静态构造已经跑过（上面 new 的时候），注册表是满的
        McpStatus = new McpStatusBarViewModel(this);

        foreach (var tab in tabs.Values.Where(tab => tab.Cards.Count > 0)) HomeTabs.Add(tab);
        SelectedHomeTab = HomeTabs[0];
        CurrentView = home;

        // 设置里开了就顺手把 MCP 网关拉起来（端口被占之类失败会进统一日志，不影响打开程序）
        if (LaunchAutomationEnabled && McpAutoStart && McpStatus is { IsStopped: true })
            McpStatus.StartGatewayCommand.Execute(null);
    }

    /// <summary>
    /// 设置（或清除）某张卡片的自定义背景：更新内存配置 → 立即持久化 → 刷新卡片显示。
    /// </summary>
    public void SetCardAppearance(string key, CardAppearance? appearance)
    {
        if (appearance is null) _cardAppearances.Remove(key);
        else _cardAppearances[key] = appearance;
        CardAppearanceStore.Save(_cardAppearances);
        Cards.FirstOrDefault(c => c.Key == key)?.RefreshAppearance(appearance);
    }

    public void OpenTool(ToolModule tool)
    {
        _activeToolTitle = tool.Title;
        IsHome = false;
        CurrentView = tool.CreateView();
        tool.OnEnter();
        StatusText = $"已进入工具：{tool.Title}";
        Log(SystemSource, $"已进入工具：{tool.Title}");
    }

    [RelayCommand]
    private void GoHome()
    {
        IsHome = true;
        CurrentView = _home;
        StatusText = "就绪。";
    }

    /// <summary>以管理员身份重启宿主程序（UAC 确认后当前实例退出，重启后回到主页）。</summary>
    [RelayCommand]
    public void ElevateRestart()
    {
        if (IsElevated)
        {
            StatusText = "当前已是管理员权限。";
            return;
        }
        if (ElevationHelper.RestartElevated(out var error))
        {
            Environment.Exit(0);
        }
        else
        {
            StatusText = error;
            Log(SystemSource, "✘ " + error);
        }
    }

    /// <summary>打开「MCP 服务」设置弹窗（标题栏 MCP 气泡里「MCP设置⚙」的命令；宿主内部也能直接调）。</summary>
    [RelayCommand]
    private void ShowMcpSettings()
    {
        if (AppDialogs.Owner is not { } owner) return;
        var win = new Views.McpSettingsWindow { DataContext = new McpSettingsViewModel() };
        _ = win.ShowDialog(owner);
    }

    void IToolHost.ShowMcpSettings() => ShowMcpSettings();

    /// <summary>
    /// 打开「程序设置」弹窗（标题栏「设置⚙」）。DataContext 就是本对象：
    /// 弹窗「常规」页的四项设置直接绑这里的属性，不在弹窗里另存一份。
    /// </summary>
    [RelayCommand]
    private void ShowAppSettings()
    {
        if (AppDialogs.Owner is not { } owner) return;
        _ = new Views.AppSettingsWindow { DataContext = this, InitialTab = Views.AppSettingsWindow.TabGeneral }.ShowDialog(owner);
    }

    void IToolHost.ShowAppSettings() => ShowAppSettings();

    [RelayCommand]
    private void ShowAiSettings()
    {
        if (AppDialogs.Owner is not { } owner) return;
        _ = new Views.AppSettingsWindow { DataContext = this, InitialTab = Views.AppSettingsWindow.TabAi }.ShowDialog(owner);
    }

    void IToolHost.ShowAiSettings() => ShowAiSettings();

    /// <summary>明确退出程序的动作，由主窗口注入（置 _exiting 再走应用的 Shutdown，见 MainWindow.ExitApp）。</summary>
    public Action? ExitRequested { get; set; }

    /// <summary>程序设置弹窗里的「退出程序」：弹窗先关掉自己再调这个。</summary>
    [RelayCommand]
    private void ExitApp() => ExitRequested?.Invoke();

    /// <summary>归集一条日志（IToolHost.Log 的实现，工具与宿主自身动作共用）。
    /// 消息以 ✔ / ✘ 开头自动识别为成功 / 失败级别。</summary>
    public void Log(string source, string message)
    {
        var level = message.StartsWith("✘") ? ToolLogLevel.Error
            : message.StartsWith("✔") ? ToolLogLevel.Success
            : ToolLogLevel.Info;
        Logs.Insert(0, new ToolLogEntry { Source = source, Message = message, Level = level });
        while (Logs.Count > MaxLogEntries) Logs.RemoveAt(Logs.Count - 1);
        // 双写 SQLite（保留 30 天，供事后排查；失败不影响内存日志）
        Services.LogHistoryStore.Write(source, level.ToString(), message);
    }

    /// <summary>清空日志：内存里的和库里的（含以前打开时留下的）一起清，界面上看到的就是库里留着的。</summary>
    [RelayCommand]
    private void ClearLogs()
    {
        Logs.Clear();
        LogHistoryStore.Clear();
    }

    /// <summary>主题记在设置表里的键（值 0=跟随系统 1=浅色 2=深色，重启保持）。</summary>
    private const string ThemeSettingKey = "theme";

    /// <summary>主题下拉框的选项，顺序与 <see cref="ThemeIndex"/> 一致。</summary>
    public IReadOnlyList<string> ThemeNames { get; } = ["跟随系统", "浅色", "深色"];

    private int _themeIndex;

    /// <summary>
    /// 主题：0=跟随系统 1=浅色 2=深色（程序设置里的下拉框直接选）。
    /// 启动时恢复保存的值走 <see cref="SetTheme"/>，不经过这里——只有用户动手选了才写回。
    /// </summary>
    public int ThemeIndex
    {
        get => _themeIndex;
        set
        {
            if (value < 0 || value >= ThemeNames.Count || value == _themeIndex) return;
            try
            {
                SetTheme(value);
                SettingsStore.Set(ThemeSettingKey, value);
                Log(SystemSource, $"主题已切换：{ThemeNames[value]}");
            }
            catch (Exception ex)
            {
                Log(SystemSource, "✘ 主题切换失败：" + ex.Message);
            }
        }
    }

    /// <summary>应用主题：0=跟随系统 1=浅色 2=深色。只改界面，不写设置表。</summary>
    private void SetTheme(int index)
    {
        _themeIndex = index;
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = index switch
            {
                1 => ThemeVariant.Light,
                2 => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
        OnPropertyChanged(nameof(ThemeIndex));
    }

    void IToolHost.Log(string source, string message) => Log(source, message);
}
