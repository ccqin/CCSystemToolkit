using System.Collections.ObjectModel;
using AiImageTool.Core;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiImageTool.Ui;

public partial class ModelRow(string id) : ObservableObject
{
    public string Id => id;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _star = "设默认";
    [ObservableProperty] private string _state = "未测试";
}

public partial class SiteWindow : Window
{
    private readonly ObservableCollection<Site> _sites;
    private readonly List<ModelRow> _rows = [];
    private readonly StudioModel _studio;
    private Site _draft = Site.New();
    private CancellationTokenSource? _request;
    public Guid Active => _draft.Id;

    public SiteWindow() : this(new StudioModel(null)) { }
    public SiteWindow(StudioModel studio)
    {
        InitializeComponent();
        _studio = studio;
        _sites = new(studio.Sites);
        Sites.ItemsSource = _sites;
        Sites.SelectionChanged += (_, _) => { if (Sites.SelectedItem is Site site) LoadSite(site); };
        Search.TextChanged += (_, _) => Filter();
        OnlyImages.IsCheckedChanged += (_, _) => Filter();
        Address.TextChanging += (_, _) => ResetStatus();
        Secret.TextChanging += (_, _) => ResetStatus();
        Deactivated += (_, _) => SetKeyVisible(false);
        Closed += (_, _) => _request?.Cancel();
        if (_sites.Count == 0) LoadSite(Site.New());
        else Sites.SelectedItem = studio.SelectedSite ?? _sites[0];
    }

    private void ResetStatus()
    {
        Message.Text = "填写地址和密钥后测试连接，或直接手动添加模型。";
        foreach (var row in _rows) row.State = "未测试";
    }

    private void ToggleKey(object? sender, RoutedEventArgs e) => SetKeyVisible(!Secret.RevealPassword);

    private void SetKeyVisible(bool visible)
    {
        Secret.RevealPassword = visible;
        var label = visible ? "隐藏密钥" : "显示密钥";
        ToolTip.SetTip(RevealKey, label);
        AutomationProperties.SetName(RevealKey, label);
    }

    private void LoadSite(Site site)
    {
        SetKeyVisible(false);
        _draft = site;
        SiteName.Text = site.Name;
        Address.Text = site.Address;
        Seconds.Value = site.Timeout;
        Secret.Text = "";
        ResetStatus();
        try { Secret.Text = site.ReadKey(); }
        catch (Exception e) { Message.Text = ImageApi.Explain(e); }
        Search.Text = "";
        Rebuild(site);
    }

    private void Rebuild(Site site)
    {
        _draft = site;
        _rows.Clear();
        var online = site.Catalog.ToHashSet();
        foreach (string id in site.Manual.Concat(site.Enabled).Concat(site.Catalog).Distinct())
            _rows.Add(new(id) { Enabled = site.Enabled.Contains(id), Star = site.Default == id ? "★ 默认" : "设默认",
                State = online.Contains(id) ? "已列出" : "未列出" });
        Summary.Text = $"站点返回 {online.Count} 个模型 · 疑似绘图 {online.Count(Site.LooksLikeImage)} 个";
        Filter();
    }

    private void Filter() => Models.ItemsSource = _rows.Where(m => (OnlyImages.IsChecked != true || Site.LooksLikeImage(m.Id)
        || m.Enabled || _draft.Manual.Contains(m.Id)) && m.Id.Contains(Search.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();

    private Site Snapshot()
    {
        var name = SiteName.Text?.Trim();
        if (string.IsNullOrEmpty(name)) throw new InvalidOperationException("请填写站点名称。");
        var enabled = _rows.Where(m => m.Enabled).Select(m => m.Id).ToArray();
        var address = ImageApi.Normalize(Address.Text ?? "");
        if (_draft.Cipher.Length != 0 && new Uri(address).Authority != new Uri(_draft.Address).Authority && Secret.Text == _draft.ReadKey())
            throw new InvalidOperationException("站点主机已更改，请新增站点并单独填写密钥。");
        return _draft with { Name = name, Address = address, Cipher = Site.Protect(Secret.Text ?? ""),
            Timeout = (int)(Seconds.Value ?? 300), Enabled = enabled,
            Default = enabled.Contains(_draft.Default) ? _draft.Default : enabled.FirstOrDefault() ?? "" };
    }

    private void Busy(bool busy)
    {
        Check.IsEnabled = Refresh.IsEnabled = Fields.IsEnabled = SitesPane.IsEnabled = FilterPane.IsEnabled = Commit.IsEnabled = Models.IsEnabled = !busy;
        Stop.IsVisible = busy;
    }

    private async void Discover(object? sender, RoutedEventArgs e)
    {
        using var cancel = new CancellationTokenSource();
        try
        {
            var site = Snapshot();
            Busy(true);
            _request = cancel;
            Message.Text = "正在请求 /models …";
            var result = await ImageApi.Discover(site, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Rebuild(site with { Catalog = result.Models });
            Message.Text = $"连接成功 · HTTP {result.Status} · {result.Milliseconds} ms · {site.Address}/models";
        }
        catch (Exception ex) { Message.Text = cancel.IsCancellationRequested ? "请求已取消。" : ImageApi.Explain(ex); }
        finally { _request = null; Busy(false); }
    }

    private async void ShowLog(object? sender, RoutedEventArgs e) => await new CallLogWindow().ShowDialog(this);
    private void Cancel(object? sender, RoutedEventArgs e) => _request?.Cancel();
    private void Manual(object? sender, RoutedEventArgs e)
    {
        if (Search.Text?.Trim() is not { Length: > 0 } id) { Message.Text = "请先在搜索框输入完整模型 ID。"; return; }
        var row = _rows.FirstOrDefault(r => r.Id == id);
        if (row == null) { row = new(id); _rows.Insert(0, row); }
        row.Enabled = true;
        _draft = _draft with { Manual = _draft.Manual.Append(id).Distinct().ToArray() };
        Filter();
    }

    private void MakeDefault(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ModelRow model }) return;
        foreach (var r in _rows) r.Star = r == model ? "★ 默认" : "设默认";
        model.Enabled = true;
        _draft = _draft with { Default = model.Id };
    }

    private async void Test(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ModelRow model }) return;
        const string prompt = "一个红色苹果，白色背景";
        using var cancel = new CancellationTokenSource();
        try
        {
            var site = Snapshot();
            if (!await Confirm(this, $"实际绘图可能产生费用。\n{site.Address}\n模型：{model.Id}\n提示词：{prompt} · 1 张\n结果将保存至作品历史。", "确认测试")) return;
            Busy(true);
            _request = cancel;
            Message.Text = "正在测试生成…";
            await _studio.Run(site, new(model.Id), prompt, [], cancel.Token);
            model.State = "已验证";
            Message.Text = "生成成功，已加入历史作品。";
        }
        catch (Exception ex)
        {
            model.State = "未验证";
            Message.Text = cancel.IsCancellationRequested ? "已停止等待，服务端仍可能计费。" : ImageApi.Explain(ex);
        }
        finally { _request = null; Busy(false); }
    }

    private void Add(object? sender, RoutedEventArgs e) { Sites.SelectedIndex = -1; LoadSite(Site.New()); }
    private async void Delete(object? sender, RoutedEventArgs e)
    {
        if (Sites.SelectedItem is not Site site || !await Confirm(this, $"删除站点“{site.Name}”？不会删除已有作品。", "删除")) return;
        try
        {
            ImageStore.SaveSites(_sites.Where(s => s.Id != site.Id).ToArray());
            _sites.Remove(site);
            if (_sites.Count == 0) LoadSite(Site.New()); else Sites.SelectedIndex = 0;
        }
        catch (Exception ex) { Message.Text = ImageApi.Explain(ex); }
    }

    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
    private void Save(object? sender, RoutedEventArgs e)
    {
        try
        {
            var site = Snapshot();
            if (site.Enabled.Length == 0) throw new InvalidOperationException("请至少勾选一个模型。");
            if (_sites.Any(s => s.Id != site.Id && s.Name == site.Name)) throw new InvalidOperationException("站点名称已存在。");
            var sites = _sites.ToList();
            int index = sites.FindIndex(s => s.Id == site.Id);
            if (index < 0) sites.Add(site); else sites[index] = site;
            ImageStore.SaveSites(sites.ToArray());
            _draft = site;
            Close();
        }
        catch (Exception ex) { Message.Text = ImageApi.Explain(ex); }
    }

    internal static Task<bool> Confirm(Window owner, string message, string action)
    {
        var dialog = new Window { Title = "AI 绘图 · 确认", Width = 440, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var cancel = new Button { Content = "取消" };
        var ok = new Button { Content = action };
        foreach (var b in new[] { cancel, ok })
        {
            AutomationProperties.SetAutomationId(b, b == ok ? "btn-ai-confirm" : "btn-ai-cancelconfirm");
            AutomationProperties.SetName(b, b.Content!.ToString()!);
            b.Click += (_, _) => dialog.Close(b == ok);
        }
        dialog.Content = new StackPanel { Margin = new Thickness(24), Spacing = 18, Children =
        {
            new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10, Children = { cancel, ok } }
        }};
        return dialog.ShowDialog<bool>(owner);
    }
}
