using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitMirror.Core;

namespace GitMirror.Ui.Views;

/// <summary>站点编辑弹窗 VM：表单 + 校验 + 就地「测试连接」（用当前填写内容，不必先保存）。</summary>
public partial class SiteEditWindowViewModel : ObservableObject
{
    public static readonly IReadOnlyList<string> Engines = ["自动", "本机中转", "GitLab 原生镜像"];

    /// <summary>编辑目标（新增时为新建的空站点；是存储里实例的拷贝，保存才写回）。</summary>
    public GitMirrorSite Model { get; }

    public bool IsNew { get; }

    public string TemplateWatermark => "（可选）例如 https://github.com/你的组织名/ 加 project 占位符";

    public string TemplateHint =>
        "项目没有导入源记录时按模板推测上游地址。占位符（写在花括号里）："
        + "project = 项目路径名，namespace = 上级路径，path = 完整路径，id = 项目编号。"
        + "例：https://github.com/acme/{project}.git";

    [ObservableProperty]
    private string _nameInput = "";

    [ObservableProperty]
    private string _baseUrlInput = "";

    [ObservableProperty]
    private string _tokenInput = "";

    [ObservableProperty]
    private string _gitHubTokenInput = "";

    [ObservableProperty]
    private string _gitHubProxyInput = "";

    [ObservableProperty]
    private string _upstreamTemplateInput = "";

    [ObservableProperty]
    private int _engineIndex;

    [ObservableProperty]
    private bool _ignoreTlsErrors;

    [ObservableProperty]
    private bool _forceDefault;

    [ObservableProperty]
    private bool _pruneDefault;

    /// <summary>校验错误提示（红色显示在保存按钮上方；为空表示无错误）。</summary>
    [ObservableProperty]
    private string _errorText = "";

    /// <summary>测试连接结果文本（按钮旁就地显示）。</summary>
    [ObservableProperty]
    private string _testResult = "";

    /// <summary>测试结果状态（样式着色：ok=绿 fail=红 busy=灰）。</summary>
    [ObservableProperty]
    private string _testState = "";

    [ObservableProperty]
    private bool _testing;

    /// <summary>是否弹出「权限怎么配」气泡：测试连接因令牌不对或权限不够而失败时自动弹出（窗口代码监听它，见 SiteEditWindow）。</summary>
    [ObservableProperty]
    private bool _showPermissions;

    public string EngineHint => EngineIndex switch
    {
        1 => "本机中转：本机 git 从 GitHub 取对象再推到 GitLab。任何 GitLab 版本与许可都可用，默认推荐。",
        2 => "GitLab 原生拉取镜像：GitLab 服务器自己去 GitHub 拉。需要 Premium / Ultimate，且服务器要能访问 GitHub。",
        _ => "自动：项目已是 GitLab 托管的拉取镜像就走原生，否则走本机中转。",
    };

    public static readonly IReadOnlyList<string> Transports = ["HTTPS + 访问令牌", "SSH（本机密钥）"];

    [ObservableProperty]
    private int _transportIndex;

    [ObservableProperty]
    private bool _syncLfs;

    public string TransportHint => TransportIndex switch
    {
        1 => "SSH：用本机的 SSH 密钥推送（公钥要先登记到 GitLab）。令牌只用来检索项目，不需要 Code: Push 权限。",
        _ => "HTTPS：用访问令牌推送。令牌要有 api 或 write_repository 范围（精细权限令牌需要 Code: Push，建议再加 Code: Download）。",
    };

    public SiteEditWindowViewModel(GitMirrorSite model, bool isNew)
    {
        Model = model;
        IsNew = isNew;
        NameInput = model.Name;
        BaseUrlInput = model.BaseUrl;
        TokenInput = model.Token;
        GitHubTokenInput = model.GitHubToken;
        GitHubProxyInput = model.GitHubProxy;
        UpstreamTemplateInput = model.UpstreamTemplate;
        EngineIndex = (int)model.Engine;
        TransportIndex = (int)model.PushTransport;
        SyncLfs = model.SyncLfs;
        IgnoreTlsErrors = model.IgnoreTlsErrors;
        ForceDefault = model.ForceByDefault;
        PruneDefault = model.PruneByDefault;
    }

    partial void OnEngineIndexChanged(int value) => OnPropertyChanged(nameof(EngineHint));
    partial void OnTransportIndexChanged(int value) => OnPropertyChanged(nameof(TransportHint));

    /// <summary>校验并写回站点（失败抛中文异常）。</summary>
    public GitMirrorSite Build()
    {
        if (string.IsNullOrWhiteSpace(NameInput)) throw new InvalidOperationException("站点名称不能为空");
        var site = BuildForTest();
        site.Name = NameInput.Trim();
        return site;
    }

    /// <summary>用当前表单内容填好站点（测试连接用；只校验地址与令牌，名称可为空）。</summary>
    private GitMirrorSite BuildForTest()
    {
        if (string.IsNullOrWhiteSpace(TokenInput))
            throw new InvalidOperationException("访问令牌不能为空（GitLab：头像 → Edit profile → Access → Personal access tokens）");
        if (UpstreamTemplateInput.Trim().Length > 0 && !UpstreamTemplateInput.Contains('{'))
            throw new InvalidOperationException(
                "上游 URL 模板里要有占位符（如 {project}）：这个模板会套用到所有没有导入源记录的项目上，"
                + "填固定地址会让它们全部指向同一个仓库。只想给某一个项目指定上游，请到项目列表里选中它，在「上游 URL」里填写后保存");
        Model.BaseUrl = UrlTools.NormalizeBaseUrl(BaseUrlInput);
        Model.Token = TokenInput.Trim();
        Model.GitHubToken = GitHubTokenInput.Trim();
        Model.GitHubProxy = GitHubProxyInput.Trim();
        Model.UpstreamTemplate = UpstreamTemplateInput.Trim();
        Model.Engine = (SyncEngine)EngineIndex;
        Model.PushTransport = (PushTransport)TransportIndex;
        Model.SyncLfs = SyncLfs;
        Model.IgnoreTlsErrors = IgnoreTlsErrors;
        Model.ForceByDefault = ForceDefault;
        Model.PruneByDefault = PruneDefault;
        if (string.IsNullOrWhiteSpace(Model.Name)) Model.Name = UrlTools.HostOf(Model.BaseUrl) ?? Model.BaseUrl;
        return Model;
    }

    /// <summary>用当前填写内容连接 GitLab（后台执行，结果就地显示）。</summary>
    [RelayCommand]
    private void TestConnection()
    {
        GitMirrorSite site;
        try
        {
            site = BuildForTest();
            ErrorText = "";
        }
        catch (Exception ex)
        {
            ErrorText = "⚠ " + ex.Message;
            TestState = "fail";
            TestResult = "❌ " + ex.Message;
            return;
        }

        // 每次测试都从「不弹」开始：连续失败时这个属性才有变化，气泡才会再自动弹一次
        ShowPermissions = false;
        Testing = true;
        TestState = "busy";
        TestResult = $"⏳ 正在连接 {UrlTools.HostOf(site.BaseUrl)} …";
        Task.Run(async () =>
        {
            string state, text;
            var showPermissions = false;
            try
            {
                using var api = new GitLabApiClient(site);
                // 读当前用户只是为了显示用户名：精细权限令牌通常不授 User: Read，缺了就只是不显示名字，
                // 不是任何问题——所以绝不能在结果里写成"缺少 xxx"（用户会以为令牌不行）
                GitLabUser? user = null;
                try
                {
                    user = await api.GetCurrentUserAsync(CancellationToken.None);
                }
                catch (GitLabApiException ex) when (ex.StatusCode == 403)
                {
                    // 没有读取用户的权限：不显示用户名即可
                }
                var version = await api.GetVersionAsync(CancellationToken.None);
                var projects = await api.ListProjectsAsync(null, CancellationToken.None);
                var imported = projects.Count(p => !string.IsNullOrWhiteSpace(p.ImportUrl));
                var withOrigin = projects.Count(p => GitMirrorResolver.OriginFromDescription(p.Description).Length > 0);
                state = "ok";
                text = "✅ 连接成功：" + (version.Length > 0 ? $"GitLab {version} · " : "")
                       + (user is null ? "" : $"{user.Name}（@{user.Username}） · ")
                       + $"可见项目 {projects.Count} 个（URL 导入 {imported} 个、描述里写了 origin 的 {withOrigin} 个）";
                // 顺手报出 GitHub 会怎么连：连不上 GitHub 时一眼能看出是代理的事
                text += SystemProxy.ResolveGitHubProxy(site) is { } githubProxy
                    ? Environment.NewLine + $"GitHub 访问：经代理 {githubProxy}"
                    : Environment.NewLine + "GitHub 访问：直连（不走代理）";
                if (await api.GetTokenInfoAsync(CancellationToken.None) is { } token)
                {
                    text += Environment.NewLine + DescribeToken(token);
                    // 能连上 ≠ 能推送：令牌没有推送所需的授权时当场说清，免得等到刷新时才 403
                    if (PushWarning(token, site.PushTransport) is { Length: > 0 } warning)
                    {
                        state = "warn";
                        text += Environment.NewLine + "⚠ " + warning;
                    }
                    else if (ReadAccessSuggestion(token, site.PushTransport) is { Length: > 0 } enhancement)
                    {
                        // 只是可以更好，不是问题：现在靠试推也能同步，所以措辞是"可选"
                        text += Environment.NewLine + enhancement;
                    }
                }
            }
            catch (Exception ex)
            {
                state = "fail";
                text = "❌ 连接失败：" + ex.Message;
                // 令牌不对或权限不够：自动弹出权限气泡，用户对着补
                showPermissions = ex is GitLabApiException { StatusCode: 401 or 403 };
            }
            Dispatcher.UIThread.Post(() =>
            {
                Testing = false;
                TestState = state;
                TestResult = text;
                if (showPermissions) ShowPermissions = true;
            });
        });
    }

    /// <summary>令牌的授权情况（经典令牌看范围，精细权限令牌看逐项授权），权限用 GitLab 界面上的叫法。</summary>
    private static string DescribeToken(GitLabTokenInfo token)
    {
        var expiry = (token.ExpiresAt is { } expires ? $"，{expires:yyyy-MM-dd} 到期" : "，未设到期时间")
                     + (token.Active ? "" : "（已失效）");
        if (!token.Granular)
            return $"令牌「{token.Name}」范围：{(token.Scopes.Length > 0 ? string.Join("/", token.Scopes) : "（无）")}{expiry}";
        var grants = token.GranularScopes.Count == 0
            ? "未授予任何权限"
            : string.Join("；", token.GranularScopes.Select(s =>
                $"{ScopeText(s.Access)}：{string.Join(" / ", s.Permissions.Select(PermissionText))}"));
        return $"精细权限令牌「{token.Name}」的授权：{grants}{expiry}";
    }

    /// <summary>
    /// GitLab 界面上权限的叫法（接口返回的是内部名，如 push_code）。
    /// 内部名取自 GitLab 源码（lib/gitlab/git_access.rb 等）与真实令牌的返回。
    /// </summary>
    internal static string PermissionText(string permission) => permission switch
    {
        "read_project" => "Project: Read",
        "read_user" => "User: Read",
        "download_code" => "Code: Download",
        "push_code" => "Code: Push",
        "read_code" => "Code: Read",
        "read_repository" => "Repository: Read",
        "read_personal_access_token" => "Personal Access Token: Read",
        "read_metadata" => "Metadata: Read",
        _ => permission,
    };

    /// <summary>授权作用的资源范围，用 GitLab 界面上的叫法。</summary>
    internal static string ScopeText(string access) => access switch
    {
        "all_memberships" => "我有权访问的所有群组和项目",
        "personal_projects" => "个人项目",
        "user" => "用户权限",
        "instance" => "全局权限",
        _ => access,
    };

    /// <summary>能连上 ≠ 能推送：令牌没有推送所需的授权时返回提醒，否则返回空串。</summary>
    private static string PushWarning(GitLabTokenInfo token, PushTransport transport)
    {
        if (transport == PushTransport.Ssh)
            return "";   // 推送走本机 SSH 密钥，不看令牌的代码权限
        if (!token.Granular)
        {
            return token.Scopes.Contains("api") || token.Scopes.Contains("write_repository") ? ""
                : "令牌没有 api / write_repository 范围：能连接和检索，但用 HTTPS 推送代码会被拒（403）。"
                  + "请重新生成令牌并勾选 api，或把推送方式改成 SSH。";
        }
        // git 推送对应精细权限 push_code（界面上的 Code: Push）
        return token.GranularScopes.SelectMany(s => s.Permissions).Contains("push_code") ? ""
            : "精细权限令牌没有 Code: Push（git 推送需要的权限）：推送到 GitLab 会被拒（403）。"
              + "重新生成令牌时在「组和项目权限 → Repository → Code」里勾上 Push，或把推送方式改成 SSH。";
    }

    /// <summary>
    /// 令牌读不了 GitLab 仓库（精细令牌没有 Code: Download）时返回一条可选的改进建议，否则返回空串。
    /// 现在靠试推照样能同步，所以措辞必须是"可选"，不能写成"缺少"。
    /// </summary>
    private static string? ReadAccessSuggestion(GitLabTokenInfo token, PushTransport transport)
    {
        if (!token.Granular || transport == PushTransport.Ssh) return null;
        return token.GranularScopes.SelectMany(s => s.Permissions).Contains("download_code") ? null
            : "ℹ 可选：令牌再加上 Code: Download（和 Push 在同一组），同步时就能先读 GitLab 仓库现状——"
              + "能发现 GitLab 上多出来的分支、算出分叉分支上 GitLab 独有的提交数。不加也能同步。";
    }
}

/// <summary>站点编辑弹窗：PickAsync 弹出模态窗，保存返回站点、取消返回 null。</summary>
public partial class SiteEditWindow : Window
{
    public SiteEditWindow()
    {
        InitializeComponent();
        // 测试连接因令牌不对或权限不够而失败时，自动把「权限怎么配」气泡弹到入口按钮上
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SiteEditWindowViewModel vm)
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName != nameof(SiteEditWindowViewModel.ShowPermissions) || !vm.ShowPermissions) return;
                    // 结果可能回来得晚、弹窗已经关了：窗口都不在了就别弹
                    if (!IsVisible) return;
                    BtnTokenPerms.Flyout?.ShowAt(BtnTokenPerms);
                };
        };
    }

    private void OkClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var site = ((SiteEditWindowViewModel)DataContext!).Build();
            Close(site);
        }
        catch (Exception ex)
        {
            // 校验失败：弹窗内红色提示 + 标题同步，窗口保持打开（直接关掉=放弃保存）
            Title = "GitLab 站点设置 — 保存失败";
            ((SiteEditWindowViewModel)DataContext!).ErrorText = "⚠ " + ex.Message;
        }
    }

    private void CancelClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close(null);

    /// <summary>弹出编辑窗：existing 为 null 表示新增（传入的应是存储实例的拷贝）。</summary>
    public static async Task<GitMirrorSite?> PickAsync(Window owner, GitMirrorSite? existing)
    {
        var win = new SiteEditWindow { DataContext = new SiteEditWindowViewModel(existing ?? new GitMirrorSite(), existing is null) };
        return await win.ShowDialog<GitMirrorSite?>(owner);
    }
}
