using AiImageTool.Core;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AiImageTool.Ui;

public partial class CallLogWindow : Window
{
    public CallLogWindow()
    {
        InitializeComponent();
        Errors.IsCheckedChanged += (_, _) => Refresh();
        Calls.SelectionChanged += (_, _) =>
        {
            Details.Text = (Calls.SelectedItem as ApiCall)?.Details ?? "";
            Details.CaretIndex = 0;
            Hint.Text = "";
        };
        Opened += (_, _) => { ApiLog.Changed += OnChanged; Refresh(); };
        Closed += (_, _) => ApiLog.Changed -= OnChanged;
    }

    private void OnChanged() => Dispatcher.UIThread.Post(Refresh);
    private void Refresh()
    {
        var rows = ApiLog.Snapshot().Where(c => Errors.IsChecked != true || !c.Success).ToArray();
        Calls.ItemsSource = rows;
        Calls.SelectedItem = rows.FirstOrDefault();
        Empty.IsVisible = rows.Length == 0;
        if (rows.Length == 0) Details.Text = "";
    }

    private void Clear(object? sender, RoutedEventArgs e) => ApiLog.Clear();
    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
    private async void CopyResponse(object? sender, RoutedEventArgs e) => await Copy((Calls.SelectedItem as ApiCall)?.Summary);
    private async void CopyDetails(object? sender, RoutedEventArgs e) => await Copy(Details.Text);
    private async Task Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) { Hint.Text = "请先选择一条记录。"; return; }
        try
        {
            if (Clipboard == null) throw new InvalidOperationException();
            await Clipboard.SetTextAsync(text);
            Hint.Text = "已复制到剪贴板。";
        }
        catch { Hint.Text = "无法写入剪贴板，请重试。"; }
    }
}
