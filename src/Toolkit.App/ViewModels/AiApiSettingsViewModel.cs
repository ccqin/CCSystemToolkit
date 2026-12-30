using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolkit.Shell.Ai;

namespace Toolkit.App.ViewModels;

/// <summary>程序设置「AI API」页的档案编辑与 OpenAI 兼容接口测试。</summary>
public partial class AiApiSettingsViewModel : ObservableObject
{
    public ObservableCollection<AiProfile> Profiles { get; } = [];
    public ObservableCollection<string> Models { get; } = [];

    [ObservableProperty] private AiProfile? _selectedProfile;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _baseUrl = "";
    [ObservableProperty] private string _apiKey = "";
    [ObservableProperty] private string _model = "";
    [ObservableProperty] private int _timeoutSeconds = 120;
    [ObservableProperty] private string _status = "OpenAI 兼容 API（/v1/models、/v1/chat/completions）。密钥仅在本机以当前 Windows 用户 DPAPI 加密保存。";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _testPrompt = "请用中文简短回复：AI API 连接测试成功。";

    public bool HasProfiles => Profiles.Count > 0;
    public bool HasSelectedProfile => SelectedProfile is not null;
    public bool IsDefault => SelectedProfile is not null && SelectedProfile.Id == AiProfileStore.DefaultId;

    public AiApiSettingsViewModel()
    {
        Reload();
        AiProfileStore.Changed += OnStoreChanged;
    }

    public void Cleanup() => AiProfileStore.Changed -= OnStoreChanged;

    private void OnStoreChanged() => Dispatcher.UIThread.Post(Reload);

    private void Reload()
    {
        var selectedId = SelectedProfile?.Id;
        Profiles.Clear();
        foreach (var profile in AiProfileStore.All) Profiles.Add(profile);
        OnPropertyChanged(nameof(HasProfiles));
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == selectedId) ?? Profiles.FirstOrDefault(p => p.Id == AiProfileStore.DefaultId) ?? Profiles.FirstOrDefault();
        if (AiProfileStore.LoadWarning is { } warning) Status = "⚠ " + warning;
    }

    partial void OnSelectedProfileChanged(AiProfile? value)
    {
        if (value is null)
        {
            Name = ""; BaseUrl = ""; ApiKey = ""; Model = ""; TimeoutSeconds = 120;
        }
        else
        {
            Name = value.Name; BaseUrl = value.BaseUrl; ApiKey = ""; Model = value.Model; TimeoutSeconds = value.TimeoutSeconds;
        }
        Models.Clear();
        if (!string.IsNullOrWhiteSpace(value?.Model)) Models.Add(value.Model);
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(HasSelectedProfile));
    }

    [RelayCommand]
    private void NewProfile()
    {
        SelectedProfile = null;
        Name = "新 API"; BaseUrl = "https://api.example.com/v1"; ApiKey = ""; Model = ""; TimeoutSeconds = 120;
        Status = "填写名称、Base URL 和 API Key；「获取模型」只调用 GET /models，不会发起计费对话。";
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (SelectedProfile is not { } profile) return;
        AiProfileStore.Delete(profile.Id);
        Reload();
        Status = $"已删除「{profile.Name}」的本机档案。";
    }

    [RelayCommand]
    private void SetDefault()
    {
        if (SelectedProfile is not { } profile) return;
        try
        {
            AiProfileStore.SetDefault(profile.Id);
            OnPropertyChanged(nameof(IsDefault));
            Status = $"✔ 已将「{profile.Name}」设为工具卡片 AI 调用的全局默认档案。";
        }
        catch (Exception ex) { Status = "✘ " + ex.Message; }
    }

    private AiProfile BuildDraft(bool requireKey)
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new InvalidOperationException("请填写档案名称。");
        var previous = SelectedProfile;
        var draft = (previous ?? new AiProfile()) with
        {
            Name = Name.Trim(),
            BaseUrl = BaseUrl.Trim(),
            Model = Model.Trim(),
            TimeoutSeconds = Math.Clamp(TimeoutSeconds, 10, 1800)
        };
        _ = AiClient.NormalizeBaseUrl(draft.BaseUrl);
        if (!string.IsNullOrWhiteSpace(ApiKey)) draft = draft.WithApiKey(ApiKey);
        else if (requireKey && string.IsNullOrWhiteSpace(draft.ProtectedApiKey)) throw new InvalidOperationException("请填写 API Key。");
        return draft;
    }

    [RelayCommand]
    private async Task FetchModelsAsync(CancellationToken cancellationToken)
    {
        try
        {
            Busy = true;
            var draft = BuildDraft(requireKey: true);
            Status = "正在请求 GET /models…";
            var models = await AiClient.ListModelsAsync(draft, cancellationToken);
            Models.Clear();
            foreach (var id in models) Models.Add(id);
            if (Models.Count > 0 && !Models.Contains(Model)) Model = Models[0];
            Status = $"✔ 连接成功：返回 {models.Count} 个模型。此操作只获取模型目录，不产生对话请求。";
        }
        catch (Exception ex) { Status = "✘ " + AiClient.Explain(ex); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private void SaveProfile()
    {
        try
        {
            var draft = BuildDraft(requireKey: true);
            AiProfileStore.Save(draft);
            ApiKey = "";
            SelectedProfile = draft;
            Reload();
            Status = $"✔ 已保存「{draft.Name}」。密钥已由 Windows 当前账户加密；设为默认后工具卡片可用 AiChat.AskAsync 调用。";
        }
        catch (Exception ex) { Status = "✘ " + AiClient.Explain(ex); }
    }

    [RelayCommand]
    private async Task TestChatAsync(CancellationToken cancellationToken)
    {
        try
        {
            Busy = true;
            var draft = BuildDraft(requireKey: true);
            if (string.IsNullOrWhiteSpace(draft.Model)) throw new InvalidOperationException("请先填写默认模型 ID。");
            Status = "正在请求对话接口…";
            var result = await AiClient.ChatAsync(draft, draft.Model, TestPrompt, "你正在执行 API 连通性测试。请简短回复，不要调用工具。", cancellationToken);
            Status = $"✔ 测试对话成功 · {result.Milliseconds} ms · {result.Model}\n{result.Text}";
        }
        catch (Exception ex) { Status = "✘ " + AiClient.Explain(ex); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private void SetModel(string? model)
    {
        if (!string.IsNullOrWhiteSpace(model)) Model = model;
    }
}
