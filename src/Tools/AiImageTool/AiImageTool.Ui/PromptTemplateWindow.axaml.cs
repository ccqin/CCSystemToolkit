using System.Text.RegularExpressions;
using AiImageTool.Core;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AiImageTool.Ui;

public partial class PromptTemplateWindow : Window
{
    private readonly StudioModel _studio;
    private PromptTemplate? _selected;

    public PromptTemplateWindow() : this(new StudioModel(null)) { }
    public PromptTemplateWindow(StudioModel studio)
    {
        InitializeComponent();
        _studio = studio;
        DataContext = studio;
        Items.ItemsSource = studio.VisibleTemplates;
        Category.ItemsSource = new[] { "全部分类" }.Concat(studio.TemplateCategories).ToArray();
        Body.TextChanged += (_, _) => UpdateEditorSummary();
    }

    private void SelectChanged(object? sender, SelectionChangedEventArgs e) => SelectTemplate(Items.SelectedItem as PromptTemplate);

    private void SelectTemplate(PromptTemplate? template)
    {
        _selected = template;
        if (template == null) return;
        TemplateName.Text = template.Name;
        Group.Text = template.Category;
        TagBox.Text = template.Tags;
        Body.Text = template.Text;
        Favorite.IsChecked = template.Favorite;
        Message.Text = template.Variables.Length == 0 ? "无变量 · " + template.Text.Length + " 字符" : "变量：" + template.Variables + $" · {template.Text.Length} 字符";
        UpdateEditorSummary();
    }

    private void UpdateEditorSummary()
    {
        var text = Body.Text ?? "";
        var variables = Regex.Matches(text, @"\{\{\s*([^{}]+?)\s*\}\}")
            .Select(m => m.Groups[1].Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Message.Text = (variables.Length == 0 ? "无变量" : "变量：" + string.Join("、", variables)) + $" · {text.Length} 字符";
        Preview.Text = Regex.Replace(text, @"\{\{\s*([^{}]+?)\s*\}\}", "【$1】");
    }

    private void RefreshList(string? selected = null)
    {
        Items.ItemsSource = _studio.VisibleTemplates;
        Category.ItemsSource = new[] { "全部分类" }.Concat(_studio.TemplateCategories).ToArray();
        if (selected != null) Items.SelectedItem = _studio.VisibleTemplates.FirstOrDefault(t => t.Id == selected);
    }

    private void CategoryChanged(object? sender, SelectionChangedEventArgs e)
    {
        _studio.TemplateCategory = Category.SelectedItem as string is { } category && category != "全部分类" ? category : null;
        RefreshList(_selected?.Id);
    }

    private static string Expand(string source, IReadOnlyDictionary<string, string> values) =>
        Regex.Replace(source, @"\{\{\s*([^{}]+?)\s*\}\}", m => values.GetValueOrDefault(m.Groups[1].Value.Trim(), ""));

    public static async Task<string?> ExpandText(string source, Window owner)
    {
        var variables = Regex.Matches(source, @"\{\{\s*([^{}]+?)\s*\}\}")
            .Select(m => m.Groups[1].Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (variables.Length == 0) return source;
        var fields = variables.Select((variable, index) =>
        {
            var box = new TextBox { PlaceholderText = variable };
            Avalonia.Automation.AutomationProperties.SetAutomationId(box, $"input-ai-variable-{index + 1}");
            Avalonia.Automation.AutomationProperties.SetName(box, variable);
            return (variable, box);
        }).ToArray();
        var dialog = new Window { Title = "填写模板变量", Width = 500, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var cancel = new Button { Content = "取消" };
        var apply = new Button { Content = "应用" };
        Avalonia.Automation.AutomationProperties.SetAutomationId(cancel, "btn-ai-cancelvariables");
        Avalonia.Automation.AutomationProperties.SetName(cancel, "取消填写变量");
        Avalonia.Automation.AutomationProperties.SetAutomationId(apply, "btn-ai-confirmvariables");
        Avalonia.Automation.AutomationProperties.SetName(apply, "应用变量");
        cancel.Click += (_, _) => dialog.Close(false);
        apply.Click += (_, _) => dialog.Close(true);
        var panel = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 9 };
        foreach (var (variable, box) in fields)
        {
            panel.Children.Add(new TextBlock { Text = variable, FontWeight = Avalonia.Media.FontWeight.SemiBold });
            panel.Children.Add(box);
        }
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(cancel); buttons.Children.Add(apply); panel.Children.Add(buttons); dialog.Content = panel;
        if (await dialog.ShowDialog<bool>(owner) != true) return null;
        return Expand(source, fields.ToDictionary(f => f.variable, f => f.box.Text ?? "", StringComparer.OrdinalIgnoreCase));
    }

    private async void New(object? sender, RoutedEventArgs e)
    {
        _selected = null;
        Items.SelectedItem = null;
                TemplateName.Text = "";
        Group.Text = "未分类";
        TagBox.Text = "";
        Body.Text = "";
        Favorite.IsChecked = false;
        Message.Text = "支持 {{名称}} 变量";
TemplateName.Focus();
    }

    private void Save(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TemplateName.Text) || string.IsNullOrWhiteSpace(Body.Text))
        { Message.Text = "名称和提示词不能为空。"; return; }
        try
        {
            var previous = _selected;
            var template = new PromptTemplate(previous?.Id ?? Guid.NewGuid().ToString("N"), TemplateName.Text.Trim(),
                string.IsNullOrWhiteSpace(Group.Text) ? "未分类" : Group.Text.Trim(), Body.Text, Favorite.IsChecked == true,
                previous?.Created ?? DateTime.Now, DateTime.Now) { Tags = TagBox.Text?.Trim() ?? "" };
            _studio.UpsertTemplate(template);
            RefreshList(template.Id);
            Message.Text = "模板已保存。";
        }
        catch (Exception ex) { Message.Text = ImageApi.Explain(ex); }
    }

    private void Duplicate(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Body.Text)) { Message.Text = "请先选择或编写一个模板。"; return; }
        _selected = null;
        TemplateName.Text = string.IsNullOrWhiteSpace(TemplateName.Text) ? "模板副本" : TemplateName.Text.Trim() + " - 副本";
        Message.Text = "已复制内容；修改名称、标签或提示词后保存即可。";
        TemplateName.Focus();
    }

    private async void Delete(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { } template) { Message.Text = "请先选中一个模板。"; return; }
        if (!await SiteWindow.Confirm(this, $"删除模板“{template.Name}”？", "删除")) return;
        try { _studio.DeleteTemplate(template); New(sender, e); RefreshList(); Message.Text = "模板已删除。"; }
        catch (Exception ex) { Message.Text = ImageApi.Explain(ex); }
    }

    private async void Import(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "导入提示词 JSON", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }] });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            var incoming = PromptTemplateStore.Import(path);
            var items = _studio.Templates.ToList();
            foreach (var item in incoming)
            {
                var name = item.Name;
                var suffix = 2;
                while (items.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"{item.Name} ({suffix++})";
                items.Add(item with { Id = Guid.NewGuid().ToString("N"), Name = name });
            }
            _studio.Templates = items.ToArray();
            _studio.SaveTemplates();
            RefreshList();
            Message.Text = $"成功导入 {incoming.Length} 个模板。";
        }
        catch (Exception ex) { Message.Text = ImageApi.Explain(ex); }
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new() { Title = "导出提示词 JSON", SuggestedFileName = "aiimage-templates.json",
                DefaultExtension = "json", FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }] });
            if (file?.TryGetLocalPath() is { } path)
            { PromptTemplateStore.Export(path, _studio.Templates); Message.Text = $"已导出 {_studio.Templates.Length} 个模板。"; }
        }
        catch (Exception ex) { Message.Text = ImageApi.Explain(ex); }
    }

    private async void Apply(object? sender, RoutedEventArgs e)
    {
        var source = _selected?.Text ?? Body.Text ?? "";
        var expanded = await ExpandText(source, this);
        if (expanded == null) return;
        _studio.Prompt = expanded;
        Close();
    }

    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
}
