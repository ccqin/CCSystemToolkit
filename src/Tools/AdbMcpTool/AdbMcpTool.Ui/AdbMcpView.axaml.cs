using System.Diagnostics;
using AdbMcpTool.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AdbMcpTool.Ui;

public partial class AdbMcpView : UserControl
{
    private static readonly AdbMcpRuntime Runtime = AdbMcpRuntime.Instance;
    private AdbViewModel Vm => (AdbViewModel)DataContext!;
    private (Point Pos, long Time, AdbDevice? Device, PixelSize Size)? _down;
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(650) };
    public AdbMcpView()
    {
        InitializeComponent();
        _hide.Tick += (_, _) => { Marker.IsVisible = false; _hide.Stop(); };
        AttachedToVisualTree += (_, _) => { Vm.PropertyChanged += ConnectionChanged; Vm.Display += Show; Runtime.Pointed += Mark; Vm.Attach(); };
        DetachedFromVisualTree += (_, _) => { PinBox.Clear(); Vm.PropertyChanged -= ConnectionChanged; Runtime.Pointed -= Mark; Vm.Detach(); Vm.Display -= Show; };
    }
    private bool _wasAllowed;
    private void ConnectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Vm.Device) || _wasAllowed != Vm.Allowed)
        {
            _wasAllowed = Vm.Allowed;
            PinBox.Clear();
        }
    }
    private void ArmPin(object? sender, RoutedEventArgs e)
    {
        var pin = PinBox.Text;
        PinBox.Clear();
        if (Vm.Device == null || string.IsNullOrEmpty(pin)) { Vm.Status = "请先选择设备并输入密码。"; return; }
        try { Runtime.ArmPin(Vm.Device, pin); }
        catch (Exception ex) { Vm.Error(ex); }
    }
    private void CancelPin(object? sender, RoutedEventArgs e) => Runtime.CancelPin();
    private async void SubmitPin(object? sender, RoutedEventArgs e)
    {
        var pin = PinBox.Text;
        PinBox.Clear();
        if (string.IsNullOrEmpty(pin)) { Vm.Status = "请先输入 PIN 或密码。"; return; }
        await Vm.SubmitPin(pin);
    }
    private void Show(Frame? frame)
    {
        var old = Screen.Source as Bitmap;
        if (frame == null) { _down = null; _hide.Stop(); Marker.IsVisible = false; Screen.Source = null; }
        else
        {
            using var stream = new MemoryStream(frame.Png, writable: false);
            Bitmap bitmap;
            try { bitmap = new Bitmap(stream); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
            {
                throw new InvalidDataException("手机画面解码失败", ex);
            }
            Screen.Source = bitmap;
        }
        old?.Dispose();
    }
    private Rect Viewport(PixelSize size)
    {
        var area = Surface.Bounds.Size;
        var scale = Math.Min(area.Width / size.Width, area.Height / size.Height);
        return new((area.Width - size.Width * scale) / 2, (area.Height - size.Height * scale) / 2, size.Width * scale, size.Height * scale);
    }
    private Point? Map(Point p, PixelSize size)
    {
        var r = Viewport(size);
        if (!r.Contains(p) || r.Width <= 0 || r.Height <= 0) return null;
        return new(Math.Min(size.Width - 1, (int)((p.X - r.X) * size.Width / r.Width)), Math.Min(size.Height - 1, (int)((p.Y - r.Y) * size.Height / r.Height)));
    }
    private void Mark(AdbDevice d, int x, int y, bool ai) => Dispatcher.UIThread.Post(() =>
    {
        if (Screen.Source is not Bitmap image || Vm.Device != d) return;
        var r = Viewport(image.PixelSize);
        Canvas.SetLeft(Marker, r.X + x * r.Width / image.PixelSize.Width - 14);
        Canvas.SetTop(Marker, r.Y + y * r.Height / image.PixelSize.Height - 14);
        Marker.Fill = ai ? Brushes.DarkOrange : Brushes.DeepSkyBlue;
        Marker.IsVisible = true;
        _hide.Stop(); _hide.Start();
    });
    private async void Press(object? sender, PointerPressedEventArgs e)
    {
        if (Screen.Source is not Bitmap image) return;
        var p = e.GetCurrentPoint(Surface);
        if (p.Properties.IsRightButtonPressed) { await Vm.Key("BACK"); return; }
        if (!p.Properties.IsLeftButtonPressed || Map(p.Position, image.PixelSize) is not { } pos) return;
        _down = (pos, Stopwatch.GetTimestamp(), Vm.Device, image.PixelSize);
        e.Pointer.Capture(Surface);
    }
    private void Lost(object? sender, PointerCaptureLostEventArgs e) => _down = null;
    private async void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (_down is not { } start) return;
        _down = null;
        e.Pointer.Capture(null);
        if (start.Device != Vm.Device || Screen.Source is not Bitmap image || image.PixelSize != start.Size || Map(e.GetPosition(Surface), start.Size) is not { } end) return;
        var ms = double.Hypot(end.X - start.Pos.X, end.Y - start.Pos.Y) < 10 ? 0 : Math.Clamp((int)Stopwatch.GetElapsedTime(start.Time).TotalMilliseconds, 80, 3000);
        await Vm.Gesture((int)start.Pos.X, (int)start.Pos.Y, (int)end.X, (int)end.Y, ms);
    }
    private void Zoom(object? sender, TappedEventArgs e)
    {
        if (Screen.Source is Bitmap image && Map(e.GetPosition(Surface), image.PixelSize) != null) return;
        Panel.IsVisible = !Panel.IsVisible;
        Grid.SetColumnSpan(MirrorPane, Panel.IsVisible ? 1 : 2);
    }
    private void Grant(object? sender, RoutedEventArgs e) => Runtime.Authorize(!Runtime.Authorized);
    private async void Browse(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new() { Title = "选择 adb.exe", FileTypeFilter = [new("ADB") { Patterns = ["adb.exe"] }] });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            Vm.PathText = path;
            await Vm.RefreshCommand.ExecuteAsync(null);
        }
        catch (Exception ex) { Vm.Error(ex); }
    }
    private async void PickApk(object? sender, RoutedEventArgs e)
    {
        if (!Vm.Online || Vm.Device is not { } target || Vm.Installing) return;
        Vm.CancelApkCommand.Execute(null);
        try
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "选择 APK 安装包", AllowMultiple = false,
                FileTypeFilter = [new("Android 安装包") { Patterns = ["*.apk"] }]
            });
            if (files.Count == 0) return;
            if (files[0].TryGetLocalPath() is { } path) Vm.PrepareApk(target, path);
            else Vm.InstallMessage = "请选择电脑上的 APK 文件。";
        }
        catch (Exception ex) { Vm.InstallMessage = ex.Message; }
    }
    private async void Save(object? sender, RoutedEventArgs e) => await Vm.Perform(async (device, ct) =>
    {
        var frame = await Runtime.Capture(device, ct);
        var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new() { Title = "保存手机截图", SuggestedFileName = $"Android-{DateTime.Now:yyyyMMdd-HHmmss}.png", DefaultExtension = "png", FileTypeChoices = [FilePickerFileTypes.ImagePng] });
        if (file == null) return;
        await using (var stream = await file.OpenWriteAsync())
        {
            stream.SetLength(0);
            await stream.WriteAsync(frame.Png, ct);
        }
        Runtime.Record("手动", "保存截图");
        Vm.Status = "截图已保存";
    });
}
