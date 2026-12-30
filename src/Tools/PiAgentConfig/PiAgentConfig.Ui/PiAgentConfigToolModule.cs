using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PiAgentConfig.Core;
using Toolkit.Shell;

namespace PiAgentConfig.Ui;

public sealed class PiAgentConfigToolModule : ToolModule
{
    public const string ToolTitle = "Pi 子代理配置";
    public override string Id => "piagentconfig";
    public override string Title => ToolTitle;
    public override string Glyph => "⚙️";
    public override ToolGroup Group => ToolGroup.Ai;
    public override string Description => "一行一个 Pi 子代理角色：配置模型和思考深度（全局 / 项目），可让默认 AI 分析每个角色的用途与建议的思考深度。";
    public override UserControl CreateView() =>
        new PiAgentConfigView { DataContext = new PiAgentConfigViewModel(new PiSettingsStore(), new PiModelCatalog(), new PiAgentCatalog(), Host) };
}
