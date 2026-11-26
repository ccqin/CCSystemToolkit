using Avalonia.Controls;
using GitMirror.Ui.ViewModels;

namespace GitMirror.Ui.Views;

/// <summary>更新日志窗口：会同步过去的提交、文件变化、上游现有文件（只读，不改 GitLab）。</summary>
public partial class ChangeLogWindow : Window
{
    public ChangeLogWindow()
    {
        InitializeComponent();
    }

    private void CloseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        // 窗口关了就别再导出：后台的 git archive 会被取消
        (DataContext as ChangeLogViewModel)?.Cancel();
        base.OnClosed(e);
    }
}
