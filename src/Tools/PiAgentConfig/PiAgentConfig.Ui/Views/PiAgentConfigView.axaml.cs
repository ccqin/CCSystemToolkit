using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PiAgentConfig.Core;

namespace PiAgentConfig.Ui;

/// <summary>代码后置只做一件事：项目目录选择器（需要 TopLevel 的 StorageProvider）。其余都在 <see cref="PiAgentConfigViewModel"/>。</summary>
public sealed partial class PiAgentConfigView : UserControl
{
    public PiAgentConfigView() => InitializeComponent();

    private async void ChooseProjectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not PiAgentConfigViewModel vm) return;
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null) return;
            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择 Pi 项目目录", AllowMultiple = false });
            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;
            vm.UseProjectDirectory(path);
        }
        catch (Exception ex) { vm.StatusText = "选择目录失败：" + ex.Message; }
    }
}
