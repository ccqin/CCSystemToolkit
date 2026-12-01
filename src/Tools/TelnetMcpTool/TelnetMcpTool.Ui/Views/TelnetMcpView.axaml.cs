using Avalonia.Controls;
using TelnetMcpTool.Ui.ViewModels;

namespace TelnetMcpTool.Ui.Views;

/// <summary>telnet MCP 工具视图：Owner 注入（剪贴板）+ 自动滚动 + 视图脱离退订。</summary>
public partial class TelnetMcpView : UserControl
{
    private TelnetMcpViewModel? _vm;

    public TelnetMcpView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BindVm();
        Loaded += (_, _) => BindVm();
        DetachedFromVisualTree += (_, _) => _vm?.Detach();
    }

    private void BindVm()
    {
        if (DataContext is not TelnetMcpViewModel vm) return;
        _vm = vm;
        vm.Owner = TopLevel.GetTopLevel(this) as Window;
        vm.ItemAdded -= OnItemAdded;
        vm.ItemAdded += OnItemAdded;
    }

    private void OnItemAdded(TelnetItemViewModel item) => LogList.ScrollIntoView(item);
}
