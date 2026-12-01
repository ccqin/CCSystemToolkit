using Avalonia.Controls;
using EjectHelper.Ui.ViewModels;

namespace EjectHelper.Ui.Views;

/// <summary>安全弹出工具视图：视图脱离时退订设备通知、停掉扫描。</summary>
public partial class EjectHelperView : UserControl
{
    private EjectHelperViewModel? _vm;

    public EjectHelperView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => _vm = DataContext as EjectHelperViewModel;
        DetachedFromVisualTree += (_, _) => _vm?.Detach();
    }
}
