using Avalonia.Controls;
using Avalonia.Interactivity;
using Toolkit.App.ViewModels;

namespace Toolkit.App.Views;

/// <summary>
/// 「程序设置」弹窗（照 MCP 服务设置窗口的做法：模态、居中于主窗口、可缩放）。
/// DataContext 是宿主的 <see cref="MainViewModel"/>：「常规」页的四项设置直接绑它的属性，
/// 「字段初始化读保存值、只有用户拨动才写回」的语义原样沿用（不在窗口里另存一份状态）。
/// </summary>
public partial class AppSettingsWindow : Window
{
    /// <summary>页签索引：常规。</summary>
    public const int TabGeneral = 0;
    /// <summary>页签索引：AI API（工具里「去配置 AI」跳过来时停在这一页）。</summary>
    public const int TabAi = 1;

    /// <summary>打开时停在哪个页签。对象初始化器里赋值即可，显示时（OnOpened）才应用到页签控件。</summary>
    public int InitialTab { get; set; } = TabGeneral;

    public AppSettingsWindow()
    {
        InitializeComponent();
        Closed += (_, _) => AiApiView.Cleanup();
    }

    // InitialTab 在对象初始化器里赋值，晚于 InitializeComponent：等显示时再应用
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (InitialTab >= 0 && InitialTab < SettingsTabs.ItemCount) SettingsTabs.SelectedIndex = InitialTab;
    }

    /// <summary>
    /// 退出程序：先关掉这个模态窗口，再让主窗口走 ExitApp（置 _exiting 再 Shutdown）——
    /// 主窗口随后的关闭请求不会被「关闭 = 藏到托盘」拦下。
    /// </summary>
    private void ExitAppClick(object? sender, RoutedEventArgs e)
    {
        Close();
        (DataContext as MainViewModel)?.ExitAppCommand.Execute(null);
    }
}
