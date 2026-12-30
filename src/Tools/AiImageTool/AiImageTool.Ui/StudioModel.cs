using System.Diagnostics;
using AiImageTool.Core;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolkit.Shell;
using Toolkit.Shell.Mcp;
using Toolkit.Shell.Storage;

namespace AiImageTool.Ui;

public sealed class AiImageToolModule : ToolModule
{
    public const string ToolTitle = "AI 绘图";
    public override string Id => "aiimage";
    public override string Title => ToolTitle;
    public override string Glyph => "🎨";
    public override string Description => "使用大模型生成图片，添加参考图并管理作品";
    public override ToolGroup Group => ToolGroup.Ai;
    private StudioView? _view;
    static AiImageToolModule() => McpServiceRegistry.Register(AiImageMcpRuntime.Instance);
    public event Action<string>? TaskNotice;
    public override UserControl CreateView()
    {
        if (_view != null) return _view;
        var studio = new StudioModel(Host);
        studio.Notification += text => TaskNotice?.Invoke(text);
        return _view = new StudioView { DataContext = studio };
    }
}

public sealed record Preferences(Guid Site, Options Options, bool Remember, string Folder, bool Compare = false);

public partial class StudioModel : ObservableObject
{
    private readonly IToolHost? _host;
    private readonly List<Work> _history = [];
    private readonly Dictionary<string, string[]> _taskReferences = [];
    private CancellationTokenSource? _cancel;
    public DrawingQueue Queue { get; }
    public string? ReferenceSource { get; set; }
    public List<byte[]> References { get; } = [];
    public event Action<string>? Notification;
    [ObservableProperty] private string? _secondModel;
    public bool CanCompare => AvailableModels.Length > 1;
    partial void OnAvailableModelsChanged(string[] value) => OnPropertyChanged(nameof(CanCompare));
    [ObservableProperty] private bool _compare;
    [ObservableProperty] private GalleryRow[] _gallery = [];
    [ObservableProperty] private PromptTemplate[] _visibleTemplates = [];
    [ObservableProperty] private string _templateFilter = "";
    [ObservableProperty] private string? _templateCategory;
    [ObservableProperty] private bool _templateFavoritesOnly;
    public string[] TemplateCategories => Templates.Select(t => t.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToArray();
    public int[] Counts { get; } = [1, 2, 3, 4];
    private PromptTemplate[] _templates = [];
    public PromptTemplate[] Templates { get => _templates; set { if (SetProperty(ref _templates, value)) { OnPropertyChanged(nameof(TemplateCategories)); SearchTemplates(); } } }
    public string[] AspectRatios { get; } = ["1:1", "4:3", "3:4", "16:9", "9:16"];
    public string[] Resolutions { get; } = ["自动", "1K", "2K"];
    public string[] Sizes { get; } = ["自动", "1024x1024", "1536x1024", "1024x1536", "1536x864", "864x1536", "1024x768", "768x1024", "自定义"];
    public string[] Qualities { get; } = ["自动", "low", "medium", "high"];
    public string[] Formats { get; } = ["自动", "png", "jpeg", "webp"];
    public string[] Backgrounds { get; } = ["自动", "transparent", "opaque"];
    [ObservableProperty] private Site[] _sites = [];
    [ObservableProperty] private Site? _selectedSite;
    [ObservableProperty] private string[] _availableModels = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGenerate))] private string? _model;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGenerate))] private string _prompt = "";
    public bool CanGenerate => !Busy && !string.IsNullOrWhiteSpace(Prompt) && SelectedSite != null && !string.IsNullOrWhiteSpace(Model);
    [ObservableProperty] private string _aspectRatio = "1:1";
    [ObservableProperty] private string _resolution = "自动";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Custom))] private string _size = "自动";
    public bool Custom => Size == "自定义";
    [ObservableProperty] private string _dimensions = "1024x1024";
    [ObservableProperty] private string _quality = "自动";
    [ObservableProperty] private string _format = "自动";
    [ObservableProperty] private string _background = "自动";
    [ObservableProperty] private int _count = 1;
    [ObservableProperty] private bool _remember = true;
    [ObservableProperty] private string _folder = ImageStore.DefaultFolder;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGenerate))] private bool _busy;
    [ObservableProperty] private string _status = "请先打开 API 设置，添加站点并测试连接。";
    public string GenerateLabel => Compare ? "对比生成" : "✨ 生成图片";
    partial void OnCompareChanged(bool value) => OnPropertyChanged(nameof(GenerateLabel));
    [ObservableProperty] private Work? _current;
    [ObservableProperty] private Work[] _visible = [];
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private bool _favorites;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EmptyPreview))] private Bitmap? _preview;
    public bool EmptyPreview => Preview is null;
    public int PromptLength => Prompt?.Length ?? 0;
    [ObservableProperty] private string _previewInfo = "";

    public StudioModel(IToolHost? host)
    {
        _host = host;
        Queue = new DrawingQueue(ExecuteJob);
        Queue.Ended += JobEnded;
        Queue.Changed += PersistJob;
        Queue.Limit = Math.Clamp(SettingsStore.Get("aiimage.concurrency", 1), 1, 4);
        Queue.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Queue.Limit)) SettingsStore.Set("aiimage.concurrency", Queue.Limit);
        };
        try
        {
            var prefs = SettingsStore.Get<Preferences>("aiimage.params");
            Reload(prefs?.Site);
            if (prefs != null)
            {
                Remember = prefs.Remember;
                Folder = prefs.Folder;
                Compare = prefs.Compare;
                Apply(prefs.Options);
            }
            Templates = PromptTemplateStore.Read();
            _ = LoadHistoryAndTasks();
        }
        catch (Exception e) { Status = ImageApi.Explain(e); }
    }

    private async Task LoadHistoryAndTasks()
    {
        try
        {
            _history.AddRange(await Task.Run(ImageStore.History));
            Search();
            var sites = Sites.ToDictionary(s => s.Id);
            var restores = new List<DrawingJobRestore>();
            foreach (var saved in await Task.Run(() => ImageTaskStore.LoadRecent(100)))
            {
                var state = Enum.TryParse<JobState>(saved.State, out var parsed) ? parsed : JobState.Failed;
                var message = saved.Message;
                if (state is JobState.Running or JobState.Stopping or JobState.Saving)
                {
                    state = JobState.Interrupted;
                    message = "程序上次在请求过程中退出；服务器是否完成未知，未自动重发以避免重复计费。检查历史作品后可手动重试。";
                }
                var site = sites.GetValueOrDefault(saved.SiteId) ?? Site.New() with
                { Id = saved.SiteId, Name = "站点已删除", Enabled = [saved.Options.Model], Default = saved.Options.Model };
                byte[][] images = [];
                var refs = saved.ReferenceFiles;
                if (state is JobState.Waiting or JobState.Interrupted or JobState.Failed or JobState.Cancelled)
                {
                    try { images = await Task.Run(() => ImageTaskStore.ReadReferences(refs)); }
                    catch (Exception e)
                    {
                        if (refs.Length != 0) { state = JobState.Failed; message = "无法恢复参考图：" + ImageApi.Explain(e); }
                    }
                }
                var request = new DrawingRequest(site, saved.Options, saved.Prompt, images, saved.Folder, saved.Remember,
                    saved.Pair, saved.Parent, saved.Id, saved.Created);
                _taskReferences[saved.Id] = refs;
                restores.Add(new(request, state, message, _history.FirstOrDefault(w => w.Id == saved.ResultId), saved.Created));
            }
            Queue.Restore(restores);
        }
        catch (Exception e) { Status = ImageApi.Explain(e); }
    }

    private void PersistJob(DrawingJob job)
    {
        try
        {
            var request = job.Request;
            var id = request.TaskId ?? job.Id;
            string[] refs;
            if (job.State == JobState.Completed) refs = [];
            else if (!_taskReferences.TryGetValue(id, out refs!))
            {
                refs = ImageTaskStore.SaveReferences(id, request.Images);
                _taskReferences[id] = refs;
            }
            string prompt = job.State == JobState.Completed && !request.Remember ? "" : request.Prompt;
            ImageTaskStore.Upsert(new ImageTaskSnapshot(id,
                request.Created > 0 ? request.Created : new DateTimeOffset(job.Created).ToUnixTimeMilliseconds(),
                request.Site.Id, request.Options, prompt, request.Folder, request.Remember, refs, request.Pair, request.Parent,
                job.State.ToString(), job.Message, job.Result?.Id));
            if (job.State == JobState.Completed && _taskReferences.Remove(id)) ImageTaskStore.ReleaseReferences(id);
        }
        catch (Exception e) { Status = "任务状态保存失败：" + ImageApi.Explain(e); }
    }

    public void Reload(Guid? id)
    {
        Sites = ImageStore.ReadSites();
        SelectedSite = Sites.FirstOrDefault(s => s.Id == id) ?? Sites.FirstOrDefault();
        Status = SelectedSite == null ? "请先打开 API 设置，添加站点并测试连接。" : "就绪 · 使用默认参数可减少接口兼容问题。";
    }

    partial void OnSelectedSiteChanged(Site? value)
    {
        // 先替换列表，再选默认值，避免 ComboBox 清空旧选项时回写 null。
        AvailableModels = value?.Enabled ?? [];
        Model = value?.Default;
        SecondModel = AvailableModels.FirstOrDefault(m => m != Model);
        OnPropertyChanged(nameof(CanGenerate));
        if (value != null) Status = "就绪 · 默认参数由服务端决定。";
    }
    partial void OnBusyChanged(bool value) => OnPropertyChanged(nameof(CanGenerate));
    partial void OnFilterChanged(string value) => Search();
    partial void OnFavoritesChanged(bool value) => Search();
    partial void OnModelChanged(string? value)
    {
        if (SecondModel == value) SecondModel = AvailableModels.FirstOrDefault(m => m != value);
    }
    private void Search()
    {
        Visible = _history.Where(w => (!Favorites || w.Favorite) && w.Details.Contains(Filter ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
        Gallery = GalleryRow.Build(Visible);
    }

    public Work? Find(string? id) => _history.FirstOrDefault(w => w.Id == id);
    public Work? Partner(Work work) => work.Pair == null ? Find(work.Parent) :
        _history.FirstOrDefault(w => w.Pair == work.Pair && w.Options.Model != work.Options.Model);

    public async Task Show(Work? work)
    {
        Current = work;
        Preview?.Dispose();
        Preview = null;
        PreviewInfo = "";
        if (work == null) return;
        try
        {
            var bitmap = await Task.Run(() => new Bitmap(work.File));
            if (Current?.Id != work.Id) { bitmap.Dispose(); return; }
            PreviewInfo = $"{bitmap.PixelSize.Width} × {bitmap.PixelSize.Height} · {work.Seconds:F1} 秒";
            Preview = bitmap;
        }
        catch { Status = "无法打开原图，文件可能已被移动或损坏。"; }
    }

    private static string Optional(string? value) => value is null or "自动" ? "" : value;

    private static string RatioSize(string ratio, string resolution)
    {
        var baseSize = resolution == "2K" ? 2048 : 1024;
        return ratio switch
        {
            "4:3" => $"{baseSize}x{baseSize * 3 / 4}",
            "3:4" => $"{baseSize * 3 / 4}x{baseSize}",
            "16:9" => $"{baseSize}x{baseSize * 9 / 16}",
            "9:16" => $"{baseSize * 9 / 16}x{baseSize}",
            _ => $"{baseSize}x{baseSize}"
        };
    }

    public string RequestSize => EffectiveSize;
    private string EffectiveSize => Custom ? Dimensions.Trim().ToLowerInvariant()
        : RatioSize(AspectRatio, Resolution == "2K" ? "2K" : "1K");
    partial void OnAspectRatioChanged(string value) => OnPropertyChanged(nameof(RequestSize));
    partial void OnResolutionChanged(string value) => OnPropertyChanged(nameof(RequestSize));
    partial void OnDimensionsChanged(string value) => OnPropertyChanged(nameof(RequestSize));
    private Options OptionsNow() => new(Model ?? "", EffectiveSize, Optional(Quality), Optional(Format), Optional(Background), Count, AspectRatio, Resolution);
    public void Persist() => SettingsStore.Set("aiimage.params", new Preferences(SelectedSite?.Id ?? Guid.Empty, OptionsNow(), Remember, Folder, Compare));
    private void Apply(Options o)
    {
        if (SelectedSite?.Enabled.Contains(o.Model) == true) Model = o.Model;
        Size = o.Size == "" ? "自动" : Sizes.Contains(o.Size) ? o.Size : "自定义";
        AspectRatio = string.IsNullOrWhiteSpace(o.AspectRatio) ? InferRatio(o.Size) : o.AspectRatio;
        Resolution = string.IsNullOrWhiteSpace(o.Resolution) ? "自动" : o.Resolution;
        if (Custom) Dimensions = o.Size;
        Quality = o.Quality == "" ? "自动" : o.Quality;
        Format = o.Format == "" ? "自动" : o.Format;
        Background = o.Background == "" ? "自动" : o.Background;
        Count = o.Count;
    }

    private static string InferRatio(string size) => size switch
    {
        "1536x1024" or "1024x768" => "4:3",
        "1024x1536" or "768x1024" => "3:4",
        "1536x864" => "16:9",
        "864x1536" => "9:16",
        _ => "1:1"
    };

    [RelayCommand]
    private void Restore()
    {
        if (Current is not { } w) return;
        SelectedSite = Sites.FirstOrDefault(s => s.Id == w.SiteId) ?? SelectedSite;
        Apply(w.Options);
        Prompt = w.Prompt;
        Status = $"参数已恢复，请核对站点、模型及参考图（原作使用 {w.References} 张，不自动恢复）。";
    }

    [RelayCommand]
    private void Favorite()
    {
        if (Current is not { } w) return;
        try
        {
            var changed = w with { Favorite = !w.Favorite };
            ImageStore.Update(changed);
            _history[_history.IndexOf(w)] = changed;
            Current = changed;
            Search();
        }
        catch (Exception e) { Status = ImageApi.Explain(e); }
    }

    public void ToggleFavorite(IEnumerable<Work> works)
    {
        try
        {
            foreach (var work in works.ToArray())
            {
                var changed = work with { Favorite = !work.Favorite };
                ImageStore.Update(changed);
                var index = _history.FindIndex(x => x.Id == work.Id);
                if (index >= 0) _history[index] = changed;
                if (Current?.Id == work.Id) Current = changed;
            }
            Search();
        }
        catch (Exception e) { Status = ImageApi.Explain(e); }
    }

    public void Remove(IEnumerable<Work> works, bool original)
    {
        try
        {
            foreach (var w in works)
            {
                ImageStore.Delete(w, original);
                _history.RemoveAll(x => x.Id == w.Id);
                if (Current?.Id == w.Id) _ = Show(null);
            }
        }
        finally { Search(); }
    }

    public DrawingRequest Capture()
    {
        if (SelectedSite == null || string.IsNullOrEmpty(Model) || !SelectedSite.Enabled.Contains(Model))
            throw new InvalidOperationException("请先在 API 设置中选择模型。");
        if (string.IsNullOrWhiteSpace(Prompt)) throw new InvalidOperationException("请输入提示词。");
        var options = OptionsNow();
        if (options.Size != "" && !System.Text.RegularExpressions.Regex.IsMatch(options.Size, @"^[1-9]\d{1,4}x[1-9]\d{1,4}$"))
            throw new InvalidOperationException("请输入宽x高，例如 1024x1024。");
        return new(SelectedSite, options, Prompt.Trim(), References.ToArray(), Folder, Remember, Parent: ReferenceSource,
            Created: DateTimeOffset.Now.ToUnixTimeMilliseconds());
    }

    public void SubmitCurrent()
    {
        var request = Capture();
        if (Compare)
        {
            if (string.IsNullOrWhiteSpace(SecondModel) || SecondModel == Model)
                throw new InvalidOperationException("请先选择与当前模型不同的第二个已启用模型。");
            Submit(request, SecondModel);
        }
        else Submit(request);
        Prompt = "";
        Status = Compare
            ? $"已加入队列：双模型对比共 2 个任务，当前队列 {Queue.Jobs.Count(j => !j.Finished)} 个待处理。"
            : $"已加入队列：{request.Options.Model}，当前队列 {Queue.Jobs.Count(j => !j.Finished)} 个待处理。提示词输入已清空。";
        Persist();
    }

    public void Submit(DrawingRequest request, string? second = null)
    {
        if (Busy) throw new InvalidOperationException("正在测试站点，请稍后再试。");
        if (second == null) Queue.Submit(request);
        else
        {
            if (!request.Site.Enabled.Contains(second) || second == request.Options.Model) throw new InvalidOperationException("请选择两个不同的已启用模型。");
            var first = request with { Pair = Guid.NewGuid().ToString("N"), Options = request.Options with { Count = 1 } };
            Queue.Submit(first, first with { Options = first.Options with { Model = second } });
        }
        Status = second == null ? $"已提交任务 #{Queue.Jobs.FirstOrDefault()?.Number ?? 0}，正在队列中处理。" : "已提交双模型对比，两个任务已加入队列。";
    }

    private async Task ExecuteJob(DrawingJob job, CancellationToken token)
    {
        var r = job.Request;
        var results = await ImageApi.Generate(r.Site, r.Options, r.Prompt, r.Images, token);
        token.ThrowIfCancellationRequested();
        job.State = JobState.Saving;
        job.Message = "正在保存…";
        var seconds = job.Watch.Elapsed.TotalSeconds;
        List<string> mismatches = [];
        foreach (var bytes in results)
        {
            string? mismatch = null;
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                using var bitmap = new Bitmap(stream);
                if (ExpectedRatio(r.Options.AspectRatio) is { } expected &&
                    Math.Abs(bitmap.PixelSize.Width * expected.Denominator - bitmap.PixelSize.Height * expected.Numerator) > Math.Max(bitmap.PixelSize.Width, bitmap.PixelSize.Height))
                    mismatch = $"{bitmap.PixelSize.Width}×{bitmap.PixelSize.Height}（期望 {r.Options.AspectRatio}）";
            }
            catch { /* ImageApi 已验证格式；尺寸检查失败不阻断保存。 */ }
            var work = await Task.Run(() => ImageStore.Save(r.Site, r.Options, r.Remember ? r.Prompt : "", r.Images.Length,
                seconds, r.Folder, bytes, r.Pair, r.Parent));
            _history.Insert(0, work);
            job.Result ??= work;
            if (mismatch != null) mismatches.Add(mismatch);
            Search();
        }
        job.Message = mismatches.Count == 0
            ? $"已保存 {results.Count} 张图片"
            : $"已保存 {results.Count} 张图片；有 {mismatches.Count} 张实际比例不符：{string.Join("、", mismatches)}";
    }

    private static (int Numerator, int Denominator)? ExpectedRatio(string ratio) => ratio switch
    {
        "4:3" => (4, 3),
        "3:4" => (3, 4),
        "16:9" => (16, 9),
        "9:16" => (9, 16),
        "1:1" => (1, 1),
        _ => null
    };

    private void JobEnded(DrawingJob job)
    {
        Status = $"任务 #{job.Number} · {job.Label} · {job.Message}";
        if (job.Result != null && !Favorites && string.IsNullOrEmpty(Filter)) _ = Show(job.Result);
        var summary = $"绘图任务 #{job.Number} {job.Label} · {job.Duration}";
        _host?.Log(AiImageToolModule.ToolTitle, (job.HasResult ? "✔ " : "△ ") + summary);
        Notification?.Invoke(summary);
    }

    private void SearchTemplates()
    {
        var query = TemplateFilter.Trim();
        VisibleTemplates = Templates.Where(t => (TemplateCategory == null || t.Category == TemplateCategory)
            && (!TemplateFavoritesOnly || t.Favorite)
            && (query.Length == 0 || $"{t.Name} {t.Category} {t.Tags} {t.Text}".Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(t => t.Favorite).ThenBy(t => t.Category).ThenBy(t => t.Name).ToArray();
    }
    partial void OnTemplateFilterChanged(string value) => SearchTemplates();
    partial void OnTemplateCategoryChanged(string? value) => SearchTemplates();
    partial void OnTemplateFavoritesOnlyChanged(bool value) => SearchTemplates();

    public void SaveTemplates()
    {
        PromptTemplateStore.Save(Templates);
        SearchTemplates();
    }

    public void UpsertTemplate(PromptTemplate template)
    {
        var items = Templates.ToList();
        var index = items.FindIndex(x => x.Id == template.Id);
        if (index < 0) items.Add(template); else items[index] = template with { Updated = DateTime.Now };
        Templates = items.ToArray();
        SaveTemplates();
    }

    public void DeleteTemplate(PromptTemplate template)
    {
        Templates = Templates.Where(t => t.Id != template.Id).ToArray();
        SaveTemplates();
    }

    public int RecoverTasks(IEnumerable<ImageTaskSnapshot> snapshots, IEnumerable<Site> availableSites)
    {
        var sites = availableSites.ToDictionary(s => s.Id);
        var restores = new List<DrawingJobRestore>();
        foreach (var saved in snapshots.Where(s => s.State == JobState.Waiting.ToString() || s.State == JobState.Interrupted.ToString()))
        {
            var site = sites.GetValueOrDefault(saved.SiteId) ?? throw new InvalidOperationException($"任务 {saved.Id} 的 API 站点已删除。");
            if (saved.Prompt.Length == 0) throw new InvalidOperationException("该任务没有可恢复的提示词，请重新提交。");
            var images = ImageTaskStore.ReadReferences(saved.ReferenceFiles);
            var request = new DrawingRequest(site, saved.Options, saved.Prompt, images, saved.Folder, saved.Remember,
                saved.Pair, saved.Parent, saved.Id, saved.Created);
            restores.Add(new(request, JobState.Waiting, "已恢复到队列", _history.FirstOrDefault(w => w.Id == saved.ResultId), saved.Created));
        }
        Queue.Restore(restores);
        return restores.Count;
    }
    private void Cancel() => _cancel?.Cancel();

    public async Task Run(Site site, Options options, string prompt, byte[][] refs, CancellationToken token)
    {
        if (Busy || Queue.Busy) throw new InvalidOperationException("请等待队列完成后再测试站点。");
        Busy = true;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        _cancel = cancel;
        var watch = Stopwatch.StartNew();
        Status = "正在生成，返回主页后仍会继续…";
        var folder = Folder;
        var savedPrompt = Remember ? prompt : "";
        try
        {
            var results = await ImageApi.Generate(site, options, prompt, refs, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Work? latest = null;
            foreach (var bytes in results)
            {
                var work = await Task.Run(() => ImageStore.Save(site, options, savedPrompt, refs.Length, watch.Elapsed.TotalSeconds, folder, bytes));
                _history.Insert(0, work);
                latest = work;
            }
            Filter = "";
            Favorites = false;
            Search();
            Status = $"已保存 {results.Count} 张图片 · 耗时 {watch.Elapsed.TotalSeconds:F1} 秒";
            _host?.Log(AiImageToolModule.ToolTitle, "✔ " + Status);
            await Show(latest);
        }
        catch { Status = "生成未完成，请检查接口状态。"; throw; }
        finally { _cancel = null; Busy = false; }
    }
}
