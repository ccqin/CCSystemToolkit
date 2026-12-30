using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Toolkit.Shell.Ai;

namespace Toolkit.App.Views;

public sealed record AiCallLogRow(string TimeText, string Operation, string Model, string Summary, string DurationText, string Endpoint);

/// <summary>进程内 AI API 调用摘要列表；不持久化提示词或密钥。</summary>
public partial class AiCallLogWindow : Window
{
    public ObservableCollection<AiCallLogRow> Rows { get; } = [];
    public string Endpoint => Rows.FirstOrDefault()?.Endpoint ?? "尚无调用记录";

    public AiCallLogWindow()
    {
        InitializeComponent();
        DataContext = this;
        Reload();
    }

    private void Reload()
    {
        Rows.Clear();
        foreach (var item in AiCallLog.Recent)
            Rows.Add(new(item.StartedAt.ToString("MM-dd HH:mm:ss"), item.Operation, item.Model, item.Summary,
                $"{item.StatusCode?.ToString() ?? "—"} · {item.Milliseconds} ms", item.Endpoint));
        // Endpoint 是只读计算属性，窗口打开时绑定会读取当前首条记录。
    }

    private void ClearClick(object? sender, RoutedEventArgs e)
    {
        AiCallLog.Clear();
        Reload();
    }

    private void CloseClick(object? sender, RoutedEventArgs e) => Close();
}
