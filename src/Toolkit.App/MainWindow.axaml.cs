using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using Toolkit.App.Services;
using Toolkit.Shell.Storage;
using Toolkit.App.ViewModels;

namespace Toolkit.App;

/// <summary>主窗口在屏幕上的位置与大小（设置表里的「window」一项，重启后恢复）。</summary>
public sealed class WindowBounds
{
    public int X { get; set; }
    public int Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    /// <summary>上次关掉时是不是最大化。</summary>
    public bool Maximized { get; set; }
}

public partial class MainWindow : Window
{
    // 标题栏手动拖拽状态（BeginMoveDrag 在 WindowDecorations=BorderOnly 下实测不生效，改纯托管实现）
    private bool _titleDrag;
    private PixelPoint _dragStartPos;
    private PixelPoint _dragStartScreen;

    private const string BoundsSettingKey = "window";

    /// <summary>启动时读到的上次位置（显示后要核对它还在不在屏幕里）。</summary>
    private WindowBounds? _savedBounds;

    /// <summary>没最大化时的位置和大小：关窗口时如果正最大化，要存的是还原后的样子。</summary>
    private PixelPoint _normalPosition;
    private Size _normalSize;
    private bool _haveNormalBounds;

    /// <summary>窗口已经关了：关闭之后系统还会补发一次「失去焦点」，那时读到的位置不可信。</summary>
    private bool _closed;

    /// <summary>托盘图标：窗口显示期间也在；最小化到托盘后靠它恢复 / 退出。</summary>
    private TrayIcon? _tray;

    /// <summary>窗口此刻藏在托盘里。藏起来之后不再记位置（隐藏的窗口查到的位置不可信）。</summary>
    private bool _hiddenToTray;

    /// <summary>上次保存的位置已经核对过一次（从托盘恢复时 OnOpened 会再跑，核对只做一次）。</summary>
    private bool _fitted;

    /// <summary>
    /// 是否把窗口位置写进设置表。无界面测试台必须关掉它：窗口在那儿的位置和大小不是真的
    /// （「藏到托盘前先记一次位置」照样会走 <see cref="SaveBounds"/>），曾把用户保存的窗口位置覆盖成 (0,0)。
    /// </summary>
    public static bool PersistBoundsEnabled { get; set; } = true;

    /// <summary>用户明确要退出（托盘右键菜单、程序设置菜单）：之后到来的关闭不再改成「藏到托盘」。</summary>
    private bool _exiting;

    public MainWindow()
    {
        InitializeComponent();
        // 失去焦点时也存一次位置（被强行结束时不至于全丢）：Window 没有 OnDeactivated 可重写，挂事件
        Deactivated += (_, _) => SaveBounds();
        InitTray();
        // 上次的位置和大小在窗口显示前就能设。先不画出来（透明），等显示后核对完位置再显示，
        // 免得窗口先出现在屏幕中间、再跳到上次的位置。
        if (SettingsStore.Get<WindowBounds>(BoundsSettingKey) is { } saved)
        {
            _savedBounds = saved;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(saved.X, saved.Y);
            if (saved.Width > 0 && saved.Height > 0)
            {
                Width = saved.Width;
                Height = saved.Height;
            }
            if (saved.Maximized) WindowState = WindowState.Maximized;
            Opacity = 0;
        }
        // 「启动后直接藏到托盘」：窗口显示后、还没画出来就藏起来（见 OnOpened），不会在屏幕上闪一下
        if (StartOptions.StartInTray) Opacity = 0;
    }

    protected override void OnOpened(EventArgs e)
    {
        try
        {
            base.OnOpened(e);
            if (!_fitted)
            {
                _fitted = true;
                if (_savedBounds is { } saved) FitToScreens(saved);
            }
            // 窗口刚显示出来、位置已经定好：先记一次。之后关窗口时句柄已经没了，查不到位置，靠的就是这一条
            if (WindowState == WindowState.Normal) TrackNormalBounds();
        }
        finally
        {
            if (StartOptions.ConsumeStartInTray())
            {
                // 开机自启带来的启动：窗口此刻还是透明的，直接藏进托盘。从托盘恢复时 OnOpened 会再跑，
                // 但参数只消费这一次，不会又藏回去
                HideToTray();
            }
            else
            {
                // 不管核对成不成，窗口都要显示出来
                Opacity = 1;
            }
        }
    }

    /// <summary>核对上次的位置：换了显示器或分辨率后它可能在屏幕外，或者窗口比屏幕还大。</summary>
    private void FitToScreens(WindowBounds saved)
    {
        var screen = Screens.ScreenFromPoint(new PixelPoint(saved.X, saved.Y)) ?? Screens.Primary;
        if (screen is null) return;
        if (Screens.ScreenFromPoint(new PixelPoint(saved.X, saved.Y)) is null)
        {
            // 不在任何屏幕里：挪回这块屏幕中间
            var area = screen.WorkingArea;
            Position = new PixelPoint(
                area.X + Math.Max(0, (area.Width - (int)(Width * screen.Scaling)) / 2),
                area.Y + Math.Max(0, (area.Height - (int)(Height * screen.Scaling)) / 2));
        }
        Width = Math.Clamp(Width, MinWidth, Math.Max(MinWidth, (screen.WorkingArea.Width - 16) / screen.Scaling));
        Height = Math.Clamp(Height, MinHeight, Math.Max(MinHeight, (screen.WorkingArea.Height - 16) / screen.Scaling));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    /// <summary>
    /// 窗口外框左上角在屏幕上的位置（物理像素）；窗口已经不存在（还没显示、或正在关闭）时为 null。
    /// 恢复时 Position 设的也是外框位置，存和取必须是同一个点，否则每次重启都会差一圈边框。
    /// 不用 Position 属性：实测居中显示之后它仍是 (0,0)，存下来重启窗口就跑到左上角。
    /// </summary>
    private PixelPoint? TopLeftOnScreen()
    {
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        return handle != IntPtr.Zero && GetWindowRect(handle, out var rect)
            ? new PixelPoint(rect.Left, rect.Top)
            : null;
    }

    /// <summary>
    /// 记下窗口此刻的位置和大小（调用方保证此刻没最大化：最大化时系统报的是另一个位置）。
    /// 窗口已经不存在时查不到位置，就保留上次记下的——关窗口那一刻就是这种情况。
    /// </summary>
    private void TrackNormalBounds()
    {
        if (TopLeftOnScreen() is { } topLeft) _normalPosition = topLeft;
        _normalSize = new Size(Width, Height);
        _haveNormalBounds = true;
    }

    /// <summary>
    /// 记住窗口现在的位置与大小（刚显示时、失去焦点时和关闭时各存一次，被强行结束也不至于全丢）。
    /// 关闭那一刻窗口已经查不到位置，存的是之前记下的；关闭之后系统还会补发一次「失去焦点」，那时不再存。
    /// </summary>
    private void SaveBounds()
    {
        if (!PersistBoundsEnabled || _closed || _hiddenToTray) return;
        if (WindowState == WindowState.Normal) TrackNormalBounds();
        if (!_haveNormalBounds) return;
        SettingsStore.Set(BoundsSettingKey, new WindowBounds
        {
            X = _normalPosition.X,
            Y = _normalPosition.Y,
            Width = _normalSize.Width,
            Height = _normalSize.Height,
            Maximized = WindowState == WindowState.Maximized,
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        try
        {
            SaveBounds();
        }
        finally
        {
            _closed = true;
            // 托盘图标随窗口移除：进程退出后它不会自己消失，会一直留在托盘里直到鼠标划过
            _tray?.Dispose();
            _tray = null;
            base.OnClosed(e);
        }
    }

    /// <summary>
    /// 托盘图标：单击恢复窗口，右键菜单「显示主窗口 / 退出」。与窗口图标是同一份多尺寸 .ico，系统按 DPI 取帧。
    /// 关闭按钮仍是退出（关窗口时一并移除图标）；只有最小化按钮会藏到托盘。
    /// </summary>
    private void InitTray()
    {
        var show = new NativeMenuItem { Header = "显示主窗口" };
        show.Click += (_, _) => BringToFront();
        var exit = new NativeMenuItem { Header = "退出" };
        exit.Click += (_, _) => ExitApp();

        var menu = new NativeMenu();
        menu.Items.Add(show);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exit);

        _tray = new TrayIcon
        {
            Icon = Icon,
            ToolTipText = "乱七八糟工具箱（单击显示主窗口）",
            Menu = menu,
        };
        _tray.Clicked += (_, _) => BringToFront();
        if (Application.Current is { } app)
            TrayIcon.SetIcons(app, new TrayIcons { _tray });
    }

    /// <summary>最小化到托盘：不缩到任务栏，而是把窗口藏起来。趁窗口还可见先记一次位置。</summary>
    private void HideToTray()
    {
        if (_hiddenToTray) return;
        SaveBounds();
        _hiddenToTray = true;
        Hide();
    }

    /// <summary>
    /// 把窗口拿到前台：另一个实例被启动时（单实例）、或托盘图标被单击时。
    /// 藏在托盘里就先显示出来；最小化着的先还原；然后激活。
    /// </summary>
    public void BringToFront()
    {
        if (_closed) return;
        if (_hiddenToTray)
        {
            ShowFromTray();
            return;
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>从托盘恢复：显示窗口（最小化着的先还原）并带到前台。</summary>
    private Window? _drawingNotice;
    internal void NotifyDrawing(string text)
    {
        if (_closed || !_hiddenToTray || Screens.Primary is not { } screen) return;
        if (_tray != null) _tray.ToolTipText = "AI 绘图 · " + text;
        _drawingNotice?.Close();
        var area = screen.WorkingArea;
        var popup = new Window
        {
            Width = 320, Height = 86, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
            CanResize = false, WindowDecorations = WindowDecorations.None,
            Position = new PixelPoint(area.Right - (int)(336 * screen.Scaling), area.Bottom - (int)(102 * screen.Scaling)),
            Content = new TextBlock { Text = "AI 绘图\n" + text, Margin = new Thickness(18), FontSize = 15 }
        };
        _drawingNotice = popup;
        popup.PointerPressed += (_, _) => BringToFront();
        popup.Closed += (_, _) => _drawingNotice = null;
        popup.Show();
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { if (_drawingNotice == popup) popup.Close(); }, TimeSpan.FromSeconds(5));
    }

    private void ShowFromTray()
    {
        _drawingNotice?.Close();
        if (_tray != null) _tray.ToolTipText = "乱七八糟工具箱（单击显示主窗口）";
        if (_closed) return;
        _hiddenToTray = false;
        // 「启动后直接藏到托盘」进来的窗口还没画出来过（构造里是透明的）
        Opacity = 1;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>
    /// 自绘标题栏：左键空白处拖拽移动窗口（指针捕获+屏幕坐标增量），双击切换最大化/还原。
    /// 落在按钮（返回/MCP/窗口控制）上的按下不处理，避免与点击冲突。
    /// </summary>
    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual v && v.FindAncestorOfType<Button>() != null) return;

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        if (WindowState != WindowState.Normal || sender is not Control bar) return;
        _titleDrag = true;
        _dragStartPos = Position;
        _dragStartScreen = Avalonia.VisualExtensions.PointToScreen(this, e.GetPosition(this));
        e.Pointer.Capture(bar);
    }

    private void TitleBar_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_titleDrag) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            EndTitleDrag(e);
            return;
        }
        var cur = Avalonia.VisualExtensions.PointToScreen(this, e.GetPosition(this));
        Position = new PixelPoint(
            _dragStartPos.X + cur.X - _dragStartScreen.X,
            _dragStartPos.Y + cur.Y - _dragStartScreen.Y);
    }

    private void TitleBar_PointerReleased(object? sender, PointerReleasedEventArgs e) => EndTitleDrag(e);

    private void EndTitleDrag(PointerEventArgs e)
    {
        _titleDrag = false;
        e.Pointer.Capture(null);
        TrackNormalBounds();   // 拖完记一下新位置
    }

    // 最小化按钮 = 藏到托盘（任务栏 / Win+D 这类系统最小化不受影响，仍是普通最小化）
    private void MinimizeClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => HideToTray();

    private void MaxRestoreClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    // 关闭按钮的行为跟着设置走（默认藏到托盘）：分流在 OnClosing，Alt+F4、系统菜单「关闭」走同一条路
    private void CloseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();

    // 气泡里的「MCP设置⚙」：先收起气泡，再弹设置窗口。设置窗口是模态的，不该压着一个没收起的气泡；
    // 气泡平时靠「点别处 / 主窗口失去激活」关闭，模态窗口弹出时不保证及时，所以这里自己收
    private void McpSettingsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        McpStatusButton.Flyout?.Hide();
        ((DataContext as MainViewModel)?.ShowMcpSettingsCommand)?.Execute(null);
    }

    /// <summary>
    /// 所有关闭请求的分流。设置成「关闭按钮 = 最小化到托盘」时，点 ✕ / Alt+F4 / 系统菜单「关闭」都只是藏到托盘；
    /// 明确的退出（托盘菜单、程序设置菜单）和系统关机不拦——拦了系统关机，Windows 会报「此应用阻止关机」。
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_exiting
            && e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            && (DataContext as MainViewModel)?.CloseToTray == true)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        base.OnClosing(e);
    }

    /// <summary>
    /// 明确退出（托盘右键菜单、程序设置菜单）：置标志后走应用的 Shutdown——还开着的对话框会一起关掉，
    /// 主窗口随后的关闭不会被 OnClosing 改成「藏到托盘」。主窗口此刻可能藏在托盘里，Shutdown 照样能关它。
    /// </summary>
    private void ExitApp()
    {
        _exiting = true;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            Close();
    }

    private void ExitAppClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ExitApp();

    // 标题栏「设置⚙」：打开程序设置弹窗（常规 / AI API；模态、居中于主窗口，与 MCP 设置窗口同一形式）
    private void AppSettingsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ((DataContext as MainViewModel)?.ShowAppSettingsCommand)?.Execute(null);

    // 「退出程序」的入口在程序设置弹窗里：把退出动作注入给 ViewModel（弹窗先关自己，再调它）。
    // DataContext 由 App 在构造之后赋值，所以在变化时接线
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainViewModel vm) vm.ExitRequested = ExitApp;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        // 要最大化 / 最小化之前先记下现在的位置和大小：系统随后就会把窗口挪走（位置属性的变化通知收不到，只能这样记）。
        // 必须赶在 base 之前：base 一执行，窗口就已经被最大化了
        if (change.Property == WindowStateProperty
            && change.OldValue is WindowState.Normal
            && change.NewValue is WindowState.Maximized or WindowState.Minimized)
        {
            TrackNormalBounds();
        }
        base.OnPropertyChanged(change);
        // 没最大化期间大小变了也记一次（拖标题栏结束时在 EndTitleDrag 里再记一次）
        if (change.Property != WindowStateProperty && WindowState == WindowState.Normal
            && (change.Property == WidthProperty || change.Property == HeightProperty))
        {
            TrackNormalBounds();
        }
        // 最大化时把按钮字形换成"还原"，还原时换回"最大化"
        if (change.Property == WindowStateProperty && MaxRestoreGlyph != null)
            MaxRestoreGlyph.Text = WindowState == WindowState.Maximized ? "❐" : "▢";
    }
}
