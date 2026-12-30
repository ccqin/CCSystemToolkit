using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PiAgentConfig.Core;
using Toolkit.Shell;
using Toolkit.Shell.Ai;

namespace PiAgentConfig.Ui;

public sealed record ModelOption(string? Value, string Label);
public sealed record ThinkingOption(string? Value, string Label);

/// <summary>表格里的一行：一个 Pi 子代理角色。模型 / 思考深度下拉直接绑这里的选中项，保存时统一写回 settings.json。</summary>
public sealed partial class PiAgentRowViewModel : ObservableObject
{
    public PiAgentRowViewModel(PiAgentDescriptor descriptor, ObservableCollection<ModelOption> models, IReadOnlyList<ThinkingOption> thinkingOptions)
    {
        Descriptor = descriptor;
        Models = models;
        ThinkingOptions = thinkingOptions;
        _selectedModel = models.FirstOrDefault();
        _selectedThinking = thinkingOptions[0];
    }

    public PiAgentDescriptor Descriptor { get; }
    public string Name => Descriptor.Name;
    public string Description => Descriptor.Description;
    public string Source => Descriptor.Source ?? "";
    public string DeclaredThinkingText => string.IsNullOrWhiteSpace(Descriptor.DeclaredThinking) ? "定义未声明 thinking" : "定义默认 thinking：" + Descriptor.DeclaredThinking;
    public bool IsExternalCli => Descriptor.IsExternalCli;
    /// <summary>外部 CLI 代理：Pi 的 model / thinking 覆盖不生效，下拉置灰。</summary>
    public bool SupportsOverride => Descriptor.SupportsModelOverride;

    public ObservableCollection<ModelOption> Models { get; }
    public IReadOnlyList<ThinkingOption> ThinkingOptions { get; }

    [ObservableProperty] private ModelOption? _selectedModel;
    [ObservableProperty] private ThinkingOption? _selectedThinking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiColumnText))]
    [NotifyPropertyChangedFor(nameof(AiToolTip))]
    [NotifyPropertyChangedFor(nameof(HasAnalysis))]
    private string _aiPurpose = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiColumnText))]
    [NotifyPropertyChangedFor(nameof(AiToolTip))]
    private string _aiHeadline = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiColumnText))]
    [NotifyPropertyChangedFor(nameof(AiToolTip))]
    private string _aiReason = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiColumnText)), NotifyPropertyChangedFor(nameof(AiToolTip))]
    private bool _hasResult;

    /// <summary>AI 真正给了结果（区别于「本组分析失败」/「未返回」这类占位文字）。</summary>
    public bool HasAnalysis => HasResult;
    public string AiColumnText => HasAnalysis ? AiHeadline : IsExternalCli ? "外部 CLI：不适用" : "尚未分析";
    public string AiToolTip => HasAnalysis
        ? string.Join("\n", new[] { AiPurpose, AiHeadline, AiReason }.Where(part => part.Length > 0))
        : "点上方「AI 分析全部角色」：把角色定义摘要发送到默认 AI，得到职责说明和思考深度建议。";
}

/// <summary>Pi 子代理配置页 VM：全局 / 项目两个范围的 settings.json，每行一个角色。</summary>
public sealed partial class PiAgentConfigViewModel : ObservableObject
{
    private static readonly ThinkingOption NoOverride = new(null, "不覆盖（继承默认）");
    private readonly PiSettingsStore _store;
    private readonly PiModelCatalog _catalog;
    private readonly PiAgentCatalog _agentCatalog;
    private readonly PiAgentAnalysisService _analysis;
    private readonly IToolHost? _host;
    private string? _analysisCacheKey;
    private IReadOnlyList<PiAgentAnalysis> _analysisCache = [];

    public IReadOnlyList<string> Scopes { get; } = ["全局", "项目"];
    public ObservableCollection<ModelOption> Models { get; } = [new(null, "继承 Pi / 子代理默认模型")];
    public IReadOnlyList<ThinkingOption> ThinkingOptions { get; } =
    [
        NoOverride,
        new("false", "完全关闭 thinking"),
        new("off", "off"),
        new("minimal", "minimal"),
        new("low", "low"),
        new("medium", "medium"),
        new("high", "high"),
        new("xhigh", "xhigh"),
        new("max", "max")
    ];
    public ObservableCollection<PiAgentRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProject))]
    private int _scopeIndex;

    [ObservableProperty] private string _projectDirectory = Environment.CurrentDirectory;
    [ObservableProperty] private string _pathText = "";
    [ObservableProperty] private ModelOption? _defaultModel;
    [ObservableProperty] private ThinkingOption? _defaultThinking;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _analysisSummary = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshModelsCommand)), NotifyCanExecuteChangedFor(nameof(AnalyzeAllCommand)), NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isBusy;

    public bool IsProject => ScopeIndex == 1;
    private string EffectiveProjectDirectory => string.IsNullOrWhiteSpace(ProjectDirectory) ? Environment.CurrentDirectory : ProjectDirectory.Trim();

    public PiAgentConfigViewModel(PiSettingsStore store, PiModelCatalog catalog, PiAgentCatalog agentCatalog, IToolHost? host = null, PiAgentAnalysisService? analysis = null)
    {
        _store = store;
        _catalog = catalog;
        _agentCatalog = agentCatalog;
        _host = host;
        _analysis = analysis ?? new PiAgentAnalysisService();
        _defaultModel = Models[0];
        _defaultThinking = NoOverride;
        Reload();
        _ = RefreshModelsAsync(CancellationToken.None);
    }

    /// <summary>用户选了项目目录：切到项目范围并重新载入。</summary>
    public void UseProjectDirectory(string path)
    {
        ProjectDirectory = path;
        if (IsProject) Reload();
        else ScopeIndex = 1; // OnScopeIndexChanged 会 Reload
    }

    partial void OnScopeIndexChanged(int value) => Reload();

    private bool CanRun() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private void Reload()
    {
        try
        {
            PathText = IsProject ? _store.GetProjectPath(EffectiveProjectDirectory) : _store.GlobalPath;
            var settings = _store.Load(IsProject, EffectiveProjectDirectory);
            var overrides = (settings["subagents"] as JsonObject)?["agentOverrides"] as JsonObject;
            var descriptors = _agentCatalog.GetAgents(EffectiveProjectDirectory, overrides?.Select(pair => pair.Key));
            Rows.Clear();
            foreach (var descriptor in descriptors)
            {
                var row = new PiAgentRowViewModel(descriptor, Models, ThinkingOptions);
                SelectModel(row, PiSettingsStore.GetModel(settings, descriptor.Name));
                SelectThinking(row, PiSettingsStore.GetThinking(settings, descriptor.Name));
                Rows.Add(row);
            }
            SelectDefaultModel(PiSettingsStore.GetModel(settings, "default"));
            DefaultThinking = FindThinking(PiSettingsStore.GetThinking(settings, "default"));
            if (_analysisCacheKey == AnalysisKey()) ApplyAnalysis(_analysisCache, "未分析");
            StatusText = $"已载入{(IsProject ? "项目" : "全局")}范围的 {Rows.Count} 个角色。";
        }
        catch (Exception ex) { StatusText = "配置读取失败：" + ex.Message; }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RefreshModelsAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            StatusText = "正在读取 Pi 可用模型…";
            var models = await _catalog.GetAvailableModelsAsync(EffectiveProjectDirectory, cancellationToken);
            Models.Clear();
            Models.Add(new ModelOption(null, "继承 Pi / 子代理默认模型"));
            foreach (var model in models) Models.Add(new ModelOption(model.Value, model.Value));
            // 模型清单变了：把各下拉重新对到新清单（配置里的值不在清单里时补一条带说明的）
            RealignSelections();
            StatusText = $"✔ 已读取 {models.Count} 个可用模型。模型及凭据由 Pi 管理。";
        }
        catch (Exception ex) { StatusText = "读取模型失败：" + ex.Message; }
        finally { IsBusy = false; }
    }

    /// <summary>把当前角色定义摘要分组交给默认 AI 分析；结果只展示、不写配置。未配置 AI 时打开宿主的 AI API 设置页。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task AnalyzeAllAsync(CancellationToken cancellationToken)
    {
        if (Rows.Count == 0) { StatusText = "没有可分析的角色。"; return; }
        IsBusy = true;
        var stopwatch = Stopwatch.StartNew();
        var chunks = _analysis.ChunkCount(Rows.Count);
        try
        {
            var profile = AiProfileStore.Default;
            var model = profile?.Model ?? "?";
            StatusText = $"正在用默认 AI（{model}）分析 {Rows.Count} 个角色（分 {chunks} 组）…";
            var progress = new Progress<int>(done =>
            {
                if (done < chunks) StatusText = $"正在用默认 AI（{model}）分析 {Rows.Count} 个角色：已完成 {done}/{chunks} 组…";
            });
            var report = await _analysis.AnalyzeAsync(Rows.Select(row => row.Descriptor).ToArray(), progress, cancellationToken);
            _analysisCacheKey = AnalysisKey();
            _analysisCache = report.Results;
            ApplyAnalysis(report.Results, report.Errors.Count > 0 ? "本组分析失败" : "AI 未返回该角色");
            var elapsed = $"{stopwatch.Elapsed.TotalSeconds:0.0} 秒，{chunks} 组";
            if (report.Complete)
            {
                AnalysisSummary = $"AI 已分析 {report.Results.Count}/{Rows.Count} 个角色（{model}，{elapsed}）。建议仅供参考，不会改动配置。";
                StatusText = "✔ " + AnalysisSummary;
            }
            else
            {
                AnalysisSummary = $"AI 已分析 {report.Results.Count}/{Rows.Count} 个角色（{model}，{elapsed}），{report.FailedChunks} 组失败：{string.Join("；", report.Errors)}";
                StatusText = "△ " + AnalysisSummary + " 可再点一次「AI 分析全部角色」重试失败的组。";
            }
            _host?.Log(PiAgentConfigToolModule.ToolTitle, StatusText);
        }
        catch (AiNotConfiguredException)
        {
            StatusText = "尚未配置默认 AI API，正在打开设置窗口…";
            _host?.ShowAiSettings();
        }
        catch (OperationCanceledException) { StatusText = "已取消 AI 分析。"; }
        catch (Exception ex)
        {
            StatusText = "AI 分析失败：" + AiClient.Explain(ex);
            _host?.Log(PiAgentConfigToolModule.ToolTitle, "✘ AI 分析角色失败：" + AiClient.Explain(ex));
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private void Save()
    {
        try
        {
            var settings = _store.Load(IsProject, EffectiveProjectDirectory);
            PiSettingsStore.SetModel(settings, "default", DefaultModel?.Value);
            PiSettingsStore.SetThinking(settings, "default", DefaultThinking?.Value);
            foreach (var row in Rows)
            {
                if (!row.SupportsOverride) continue;
                PiSettingsStore.SetModel(settings, row.Name, row.SelectedModel?.Value);
                PiSettingsStore.SetThinking(settings, row.Name, row.SelectedThinking?.Value);
            }
            _store.Save(IsProject, EffectiveProjectDirectory, settings);
            StatusText = "✔ 已保存。Pi 子代理将在下一次启动时使用这些模型与思考深度设置。";
        }
        catch (Exception ex) { StatusText = "保存失败：" + ex.Message; }
    }

    private void ApplyAnalysis(IReadOnlyList<PiAgentAnalysis> results, string missingText)
    {
        var byName = results.ToDictionary(result => result.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows)
        {
            if (!byName.TryGetValue(row.Name, out var result))
            {
                row.AiHeadline = row.IsExternalCli ? "外部 CLI：不适用" : missingText;
                row.AiReason = "";
                row.AiPurpose = "";
                row.HasResult = false;
                continue;
            }
            row.HasResult = true;
            row.AiPurpose = result.Purpose;
            row.AiHeadline = row.IsExternalCli ? "外部 CLI：不适用" : result.Headline;
            row.AiReason = result.Reason;
        }
    }

    /// <summary>分析缓存按角色定义摘要算键：定义文件变了就得重新分析。</summary>
    private string AnalysisKey()
    {
        var text = string.Join("\n", Rows.Select(row => row.Descriptor.ToAnalysisText()));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private void RealignSelections()
    {
        SelectDefaultModel(DefaultModel?.Value);
        foreach (var row in Rows) SelectModel(row, row.SelectedModel?.Value);
    }

    private void SelectDefaultModel(string? model)
    {
        DefaultModel = Models.FirstOrDefault(item => string.Equals(item.Value, model, StringComparison.OrdinalIgnoreCase)) ?? Models[0];
    }

    private void SelectModel(PiAgentRowViewModel row, string? model)
    {
        var option = Models.FirstOrDefault(item => string.Equals(item.Value, model, StringComparison.OrdinalIgnoreCase));
        if (option is null && !string.IsNullOrWhiteSpace(model))
        {
            option = new ModelOption(model, model + "（当前配置，未在可用列表中）");
            Models.Add(option);
        }
        row.SelectedModel = option ?? Models[0];
    }

    private ThinkingOption FindThinking(string? thinking) =>
        ThinkingOptions.FirstOrDefault(option => string.Equals(option.Value, thinking, StringComparison.OrdinalIgnoreCase)) ?? NoOverride;

    private void SelectThinking(PiAgentRowViewModel row, string? thinking) => row.SelectedThinking = FindThinking(thinking);
}
