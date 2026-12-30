using Avalonia.Controls;
using Avalonia.Interactivity;
using Toolkit.App.ViewModels;

namespace Toolkit.App.Views;

/// <summary>程序设置中的 AI API 档案编辑器。</summary>
public partial class AiApiSettingsView : UserControl
{
    private readonly AiApiSettingsViewModel _vm = new();

    public void Cleanup() => _vm.Cleanup();

    private void ToggleKey(object? sender, RoutedEventArgs e)
    {
        if (ApiKeyBox is null || RevealKey is null) return;
        ApiKeyBox.RevealPassword = !ApiKeyBox.RevealPassword;
        var label = ApiKeyBox.RevealPassword ? "隐藏密钥" : "显示密钥";
        ToolTip.SetTip(RevealKey, label);
        Avalonia.Automation.AutomationProperties.SetName(RevealKey, label);
    }

    private async void CallLogClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner) await new AiCallLogWindow().ShowDialog(owner);
    }

    private async void TestChatClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AiApiSettingsViewModel vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new Window
        {
            Title = "AI API · 测试对话确认", Width = 480, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var cancel = new Button { Content = "取消" };
        var send = new Button { Content = "发送测试请求" };
        Avalonia.Automation.AutomationProperties.SetAutomationId(cancel, "btn-aiapi-canceltest");
        Avalonia.Automation.AutomationProperties.SetName(cancel, "取消AI API测试");
        Avalonia.Automation.AutomationProperties.SetAutomationId(send, "btn-aiapi-confirmtest");
        Avalonia.Automation.AutomationProperties.SetName(send, "确认发送AI API测试");
        cancel.Click += (_, _) => dialog.Close(false);
        send.Click += (_, _) => dialog.Close(true);
        dialog.Content = new StackPanel { Margin = new Avalonia.Thickness(22), Spacing = 14, Children =
        {
            new TextBlock { Text = $"将向所选供应商发送一条真实的 /chat/completions 请求。供应商可能收费，取消或超时也不保证服务端停止处理。\n\nBase URL：{vm.BaseUrl}\n模型：{vm.Model}\n\n发送内容：{vm.TestPrompt}", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Children = { cancel, send } }
        }};
        bool confirmed = await dialog.ShowDialog<bool>(owner);
        if (confirmed) await vm.TestChatCommand.ExecuteAsync(CancellationToken.None);
    }

    public AiApiSettingsView()
    {
        InitializeComponent();
        DataContext = _vm;
    }
}
