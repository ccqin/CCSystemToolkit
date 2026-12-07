using System.Collections.ObjectModel;
using Toolkit.Shell;

namespace Toolkit.App.ViewModels;

/// <summary>
/// 主页的一个页签：一组卡片（按 <see cref="ToolModule.Group"/> 分）。
/// 卡片实例与 <see cref="MainViewModel.Cards"/> 是同一批，卡片背景设置两边同时生效。
/// </summary>
public sealed class HomeTabViewModel
{
    public required ToolGroup Group { get; init; }

    /// <summary>页签项的 AutomationId（tab-home-system 等）。</summary>
    public required string TabId { get; init; }

    /// <summary>页签图标与标题。</summary>
    public required string Glyph { get; init; }
    public required string Title { get; init; }

    public ObservableCollection<ToolCardViewModel> Cards { get; } = [];
}
