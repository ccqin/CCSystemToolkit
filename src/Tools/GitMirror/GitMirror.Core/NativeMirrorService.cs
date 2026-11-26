namespace GitMirror.Core;

/// <summary>
/// GitLab 原生拉取镜像引擎：写入/更新项目的拉取镜像配置，触发「立即更新」，再轮询到结束。
/// 拉取动作发生在 GitLab 服务器上（服务器要能访问上游）；需要 Premium / Ultimate 许可。
/// </summary>
public static class NativeMirrorService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    /// <summary>触发后多久没看到 scheduled/started 就认定本次没有触发成功。</summary>
    private static readonly TimeSpan TriggerGrace = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(10);

    public static async Task<SyncResult> SyncAsync(GitLabApiClient api, GitLabProject project, string upstream,
        SyncOptions options, bool confirmed, string? gitHubToken, Action<string, int?>? progress, CancellationToken ct)
    {
        var overwrite = options.Force && confirmed;
        var url = upstream.Trim();
        var display = UrlTools.ScrubCredentials(url);
        var credentials = UrlTools.GetUserInfo(url);
        // 没有内嵌凭据时用站点里的 GitHub 令牌（GitLab 服务器自己去访问 GitHub 要用它）
        var gitHubTokenTrimmed = gitHubToken?.Trim() ?? "";
        var useGitHubToken = credentials is null && gitHubTokenTrimmed.Length > 0 && UrlTools.IsGitHub(url);
        var path = project.PathWithNamespace;

        progress?.Invoke("读取 GitLab 拉取镜像配置", null);
        var mirror = await api.GetPullMirrorAsync(project.Id, ct).ConfigureAwait(false);
        var legacy = mirror is null;
        var configured = false;
        if (mirror is null)
        {
            // GitLab < 17.6 没有独立的镜像接口：改项目的 import_url 并打开 mirror（凭据必须内嵌在地址里）
            configured = true;
            var fetchUrl = useGitHubToken ? UrlTools.WithCredentials(url, "x-access-token", gitHubTokenTrimmed) : url;
            if (!await api.LegacyEnableMirrorAsync(project.Id, fetchUrl, overwrite, ct).ConfigureAwait(false))
                throw new InvalidOperationException(
                    "当前 GitLab 不支持拉取镜像：这是 Premium / Ultimate 许可功能（免费版会忽略 mirror 参数）。请把站点的同步引擎改用「本机中转」");
        }
        else
        {
            var sameTarget = string.Equals(
                UrlTools.TrimDotGit(UrlTools.ScrubCredentials(mirror.Url)).TrimEnd('/'),
                UrlTools.TrimDotGit(display).TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            if (!mirror.Enabled || !sameTarget || (overwrite && !mirror.OverwritesDiverged))
            {
                configured = true;
                progress?.Invoke("写入拉取镜像配置", null);
                mirror = await api.SetPullMirrorAsync(project.Id, display,
                    useGitHubToken ? "x-access-token" : credentials?.User,
                    useGitHubToken ? gitHubTokenTrimmed : credentials?.Password,
                    overwrite || mirror.OverwritesDiverged, ct).ConfigureAwait(false);
            }
        }

        progress?.Invoke("已触发，等待 GitLab 拉取", null);
        var triggered = await api.TriggerPullAsync(project.Id, ct).ConfigureAwait(false);

        // 勾了强制但还没确认：这一轮不动「覆盖分叉分支」这个长期生效的设置，等用户点「确认继续」
        var pendingOverwrite = options.Force && !confirmed && mirror?.OverwritesDiverged != true;
        // 结果里展示的是轮询到的最终状态（而不是触发前那份配置）
        var statusText = mirror?.UpdateStatus ?? "";
        var overwriteOn = mirror?.OverwritesDiverged == true;
        SyncResult Finish(string summary, bool success = false, DateTime? lastUpdate = null) => new()
        {
            Summary = summary,
            Success = success,
            PendingForce = pendingOverwrite,
            EngineText = GitMirrorSite.EngineText(SyncEngine.Native),
            Detail = "引擎：GitLab 原生拉取镜像（由 GitLab 服务器自己访问上游）" + Environment.NewLine
                     + $"上游 {display} → GitLab {project.WebUrl}" + Environment.NewLine
                     + $"镜像状态：{statusText}" + (lastUpdate is { } t ? $" · 本次完成于 {t:HH:mm:ss}" : "") + Environment.NewLine
                     + $"覆盖分叉分支：{(overwriteOn ? "开" : "关")}（在 GitLab 项目「设置 → 仓库 → 镜像仓库」里调整）",
        };

        if (!configured && !triggered)
            return Finish($"△ {path}：镜像配置已是最新，但当前 GitLab 版本没有「立即更新」接口——GitLab 会按定时间隔（不短于 5 分钟）自动拉取");

        // 轮询：先看到 scheduled/started 才算本次触发成功，再等它结束
        var baseline = mirror?.LastUpdateAt;
        var sawRunning = false;
        var completed = false;
        DateTime? finishedAt = null;
        var waited = TimeSpan.Zero;
        while (!completed && waited < MaxWait)
        {
            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
            waited += PollInterval;
            if (legacy)
            {
                var state = await api.GetProjectAsync(project.Id, ct).ConfigureAwait(false);
                statusText = state.ImportStatus;
                if (state.ImportStatus is "scheduled" or "started") sawRunning = true;
                else if (state.ImportStatus is "failed" or "timeout")
                    return Finish($"✘ {path}：GitLab 拉取镜像失败：{state.ImportError ?? state.ImportStatus}");
                if (sawRunning && state.ImportStatus is "finished" or "none")
                    completed = true;
                else if (!sawRunning && waited >= TriggerGrace)
                    break;
            }
            else
            {
                var state = await api.GetPullMirrorAsync(project.Id, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("读取镜像状态失败（接口返回 404）");
                statusText = state.UpdateStatus;
                overwriteOn = state.OverwritesDiverged;
                if (state.UpdateStatus is "scheduled" or "started") sawRunning = true;
                if (state.UpdateStatus == "failed")
                    return Finish($"✘ {path}：GitLab 拉取镜像失败：{state.LastError ?? "未知原因"}");
                var updated = state.LastUpdateAt != baseline;
                if (state.UpdateStatus == "finished" && (sawRunning || updated))
                {
                    completed = true;
                    finishedAt = state.LastUpdateAt;
                }
                else if (!sawRunning && !updated && waited >= TriggerGrace)
                    break;
            }
        }

        if (!completed)
        {
            return Finish(waited >= MaxWait
                ? $"△ {path}：已触发，但 {MaxWait.TotalMinutes:F0} 分钟内没完成——GitLab 对手动触发有最小间隔限制，大仓库首次拉取也慢；稍后到项目「设置 → 仓库 → 镜像仓库」看进度"
                : $"△ {path}：镜像配置已是最新，GitLab 没有立即开始拉取——它会按定时间隔（不短于 5 分钟）自动拉取");
        }

        return Finish(pendingOverwrite
                ? $"△ {path}：GitLab 已从上游拉取完成；「覆盖分叉分支」未启用——点「确认继续」启用并再拉取一次"
                : $"✔ {path}：GitLab 已从上游拉取完成（原生镜像）",
            success: true, finishedAt);
    }
}
