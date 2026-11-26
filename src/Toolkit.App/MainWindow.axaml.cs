using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Toolkit.Shell.Storage;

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

    public MainWindow()
    {
        InitializeComponent();
        // 失去焦点时也存一次位置（被强行结束时不至于全丢）：Window 没有 OnDeactivated 可重写，挂事件
        Deactivated += (_, _) => SaveBounds();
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
    }

    protected override void OnOpened(EventArgs e)
    {
        try
        {
            base.OnOpened(e);
            if (_savedBounds is { } saved) FitToScreens(saved);
            // 窗口刚显示出来、位置已经定好：先记一次。之后关窗口时句柄已经没了，查不到位置，靠的就是这一条
            if (WindowState == WindowState.Normal) TrackNormalBounds();
        }
        finally
        {
            // 不管核对成不成，窗口都要显示出来
            Opacity = 1;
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
        if (_closed) return;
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
            base.OnClosed(e);
        }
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

    private void MinimizeClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaxRestoreClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();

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
