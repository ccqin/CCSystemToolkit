using Avalonia.Controls;
using GitMirror.Ui.ViewModels;

namespace GitMirror.Ui.Views;

/// <summary>仓库同步视图：Owner 注入（弹窗/剪贴板用）+ 列宽记忆 + 视图脱离退订（同步任务在运行时里继续）。</summary>
public partial class GitMirrorView : UserControl
{
    private GitMirrorViewModel? _vm;
    private ColumnWidthMemory? _columnWidths;

    public GitMirrorView()
    {
        InitializeComponent();
        // 用户拖动过的列宽存放在本机，下次打开保持
        _columnWidths = ColumnWidthMemory.Attach(GridProjects);
        DataContextChanged += (_, _) => BindVm();
        Loaded += (_, _) => BindVm();
        DetachedFromVisualTree += (_, _) => _vm?.Detach();
    }

    private void BindVm()
    {
        if (DataContext is not GitMirrorViewModel vm) return;
        _vm = vm;
        vm.Owner = TopLevel.GetTopLevel(this) as Window;
    }

    /// <summary>「↺ 列宽」：表格列宽恢复成 XAML 里的默认值。</summary>
    private void ResetColumnWidths(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _columnWidths?.Reset();
        _vm?.Note("已把项目表格的列宽恢复成默认（拖动表头边缘可以再调）");
    }
}
