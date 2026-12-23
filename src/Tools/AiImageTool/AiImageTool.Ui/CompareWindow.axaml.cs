using AiImageTool.Core;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace AiImageTool.Ui;

public partial class CompareWindow : Window
{
    private readonly Work? _left;
    private readonly Work? _right;
    private Bitmap? _leftBitmap;
    private Bitmap? _rightBitmap;

    public CompareWindow()
    {
        InitializeComponent();
    }

    public CompareWindow(Work left, Work right) : this()
    {
        _left = left;
        _right = right;
        Configure();
    }

    private void Configure()
    {
        if (_left is null || _right is null) return;
        Title = $"AI 绘图 · {_left.Options.Model} / {_right.Options.Model}";
        LeftTitle.Text = $"{_left.Options.Model} · {_left.Seconds:F1} 秒";
        RightTitle.Text = $"{_right.Options.Model} · {_right.Seconds:F1} 秒";
        Prompt.Text = _left.Prompt.Length == 0 ? "（未记录提示词）" : _left.Prompt;
        Info.Text = $"左图：{Path.GetFileName(_left.File)}    右图：{Path.GetFileName(_right.File)}";
        Opened += async (_, _) => await LoadImages();
        Closed += (_, _) => { _leftBitmap?.Dispose(); _rightBitmap?.Dispose(); };
    }

    /* constructors are intentionally public for Avalonia's XAML loader. */
    private async Task LoadImages()
    {
        try
        {
            if (_left is null || _right is null) return;
            var bitmaps = await Task.Run(() => (new Bitmap(_left.File), new Bitmap(_right.File)));
            _leftBitmap = bitmaps.Item1;
            _rightBitmap = bitmaps.Item2;
            LeftImage.Source = _leftBitmap;
            RightImage.Source = _rightBitmap;
        }
        catch
        {
            Prompt.Text += "\n（有一张图片无法打开，文件可能已被移动或损坏。）";
        }
    }

    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
}
