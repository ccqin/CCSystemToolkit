using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace GitMirror.Core;

/// <summary>git 命令调用失败（消息已脱敏并带排查提示）。</summary>
public sealed class GitOperationException : Exception
{
    public GitOperationException(string message) : base(message) { }
}

/// <summary>一次 git 命令的结果（输出已脱敏）。</summary>
public sealed class GitCommandResult
{
    public int ExitCode { get; init; }
    public string StdOut { get; init; } = "";
    public string StdErr { get; init; } = "";
    public bool Ok => ExitCode == 0;
}

/// <summary>git 调用上下文：需要脱敏的密钥、进度回调、TLS 选项。</summary>
public sealed class GitRunContext
{
    private string _stage = "";

    public List<string> Secrets { get; } = [];
    public bool IgnoreTlsErrors { get; init; }

    /// <summary>单条命令的时间上限：防止网络卡死让同步永远挂着，到点杀掉整个进程树。</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromHours(1);

    /// <summary>访问 GitHub 用的代理（null = 直连）：只作用于命令里出现 github.com 地址的时候。</summary>
    public string? GitHubProxy { get; init; }

    /// <summary>进度回调（阶段文本，百分比 0-100 或 null）。</summary>
    public Action<string, int?>? Progress { get; init; }

    /// <summary>上报进度；stage 为空表示沿用上一阶段。</summary>
    public void Report(string stage, int? percent = null)
    {
        if (stage.Length > 0) _stage = stage;
        Progress?.Invoke(_stage, percent);
    }
}

/// <summary>本机 git 命令行封装：探测、非交互调用、输出脱敏、ls-remote / push --porcelain 解析。</summary>
public static class GitCommandLine
{
    /// <summary>取对象/写对象的进度行（"Receiving objects:  45% (450/1000)…"）。</summary>
    private static readonly Regex PercentPattern = new(@"(\d{1,3})% \(", RegexOptions.Compiled);

    /// <summary>可执行文件路径（"git" = 走 PATH）；探测失败为 null。</summary>
    public static string? GitPath { get; private set; }

    public static string? Version { get; private set; }

    /// <summary>探测失败时的中文说明（含安装指引）。</summary>
    public static string? ProbeError { get; private set; }

    /// <summary>
    /// 探测本机 git：PATH 优先，其次常见安装位置。成功返回版本号并填充 <see cref="GitPath"/>；
    /// 失败返回空串并填充 <see cref="ProbeError"/>。
    /// </summary>
    public static string Probe()
    {
        var candidates = new List<string> { "git" };
        foreach (var root in new[] { ProgramFiles(), Environment.GetEnvironmentVariable("ProgramFiles(x86)"), LocalPrograms() })
        {
            if (!string.IsNullOrEmpty(root)) candidates.Add(Path.Combine(root, "Git", "cmd", "git.exe"));
        }
        candidates.Add(@"C:\Git\cmd\git.exe");

        foreach (var candidate in candidates)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = candidate,
                    Arguments = "--version",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var process = Process.Start(psi);
                if (process is null) continue;
                var output = process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(10000))
                {
                    process.Kill(entireProcessTree: true);
                    continue;
                }
                if (process.ExitCode != 0 || !output.StartsWith("git version", StringComparison.Ordinal)) continue;
                GitPath = candidate;
                Version = output.Trim()["git version ".Length..].Trim();
                ProbeError = null;
                return Version;
            }
            catch
            {
                // 该候选不可用，试下一个
            }
        }
        GitPath = null;
        Version = null;
        ProbeError = "未找到 git：本机中转同步需要 Git for Windows（https://git-scm.com/download/win）。"
                     + "安装后重新打开工具集，或把 git 所在目录加入 PATH。";
        return "";
    }

    private static string? ProgramFiles() => Environment.GetEnvironmentVariable("ProgramFiles");

    private static string? LocalPrograms() =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } local
            ? Path.Combine(local, "Programs")
            : null;

    /// <summary>在 workDir 里执行一条 git 命令（不抛错；调用方看 ExitCode）。</summary>
    public static async Task<GitCommandResult> RunAsync(string workDir, IReadOnlyList<string> args, GitRunContext ctx, CancellationToken ct)
    {
        var git = GitPath ?? throw new InvalidOperationException(ProbeError ?? "本机未安装 git");
        var psi = new ProcessStartInfo
        {
            FileName = git,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var usesGitHub = args.Any(a => a.Contains("github.com", StringComparison.OrdinalIgnoreCase));
        foreach (var a in CommonArgs(ctx, usesGitHub)) psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);

        // 全程非交互：缺凭据直接失败，不弹终端 / 凭据管理器 / askpass 窗口
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "never";
        psi.Environment.Remove("GIT_ASKPASS");
        psi.Environment.Remove("SSH_ASKPASS");
        // 宿主环境里残留的仓库变量会把命令指向别的仓库
        psi.Environment.Remove("GIT_DIR");
        psi.Environment.Remove("GIT_WORK_TREE");
        psi.Environment.Remove("GIT_INDEX_FILE");
        // SSH 走非交互：不会卡在密码 / 主机指纹确认上，而是直接失败并给出原因。
        // 沿用用户自己的 SSH 配置（GIT_SSH_COMMAND / core.sshCommand / GIT_SSH），只补一个 BatchMode。
        var ssh = psi.Environment.TryGetValue("GIT_SSH_COMMAND", out var sshCommand) && !string.IsNullOrEmpty(sshCommand) ? sshCommand
            : CoreSshCommand() is { } configured ? configured
            : psi.Environment.TryGetValue("GIT_SSH", out var gitSsh) && !string.IsNullOrEmpty(gitSsh) ? gitSsh
            : "ssh";
        ssh += " -o BatchMode=yes";
        psi.Environment["GIT_SSH_COMMAND"] = ssh;

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"无法启动 git（{git}）：{ex.Message}", ex);
        }

        // 用户点「停止」（ct）与到点超时（deadline）都会杀进程树；这里靠 ct 是否已取消区分两者
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timeout = ctx.CommandTimeout;
        if (timeout > TimeSpan.Zero) deadline.CancelAfter(timeout);
        using var kill = deadline.Token.Register(() => { try { process.Kill(entireProcessTree: true); } catch { } });
        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderrTask = ReadProgressAsync(process.StandardError, ctx, deadline.Token);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return new GitCommandResult
            {
                ExitCode = process.ExitCode,
                StdOut = UrlTools.MaskSecrets(stdout, ctx.Secrets),
                StdErr = UrlTools.MaskSecrets(stderr, ctx.Secrets),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var minutes = timeout.TotalMinutes >= 1 ? $"{timeout.TotalMinutes:F0} 分钟" : $"{timeout.TotalSeconds:F0} 秒";
            throw new GitOperationException(
                $"「git {(args.Count > 0 ? args[0] : "")}」超过 {minutes} 没有结束，已终止。多半是到 GitHub / GitLab 的网络卡住了，"
                + "请检查网络与代理；大仓库首次同步请等网络稳定后再试");
        }
    }

    private static string? _coreSshCommand;
    private static bool _coreSshProbed;

    /// <summary>用户在 git 配置里设的 core.sshCommand（如指定了私钥），只查一次。</summary>
    private static string? CoreSshCommand()
    {
        if (_coreSshProbed) return _coreSshCommand;
        _coreSshProbed = true;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = GitPath ?? "git",
                Arguments = "config --get core.sshCommand",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(psi);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd().Trim();
            _coreSshCommand = process.WaitForExit(5000) && process.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch
        {
            _coreSshCommand = null;
        }
        return _coreSshCommand;
    }

    private static IEnumerable<string> CommonArgs(GitRunContext ctx, bool usesGitHub)
    {
        yield return "-c";
        yield return "core.quotePath=false";   // 非 ASCII 引用名原样输出
        yield return "-c";
        yield return "gc.auto=0";              // 取对象时不做自动回收（大仓库会卡住同步）
        if (!ctx.IgnoreTlsErrors) goto TlsDone;
        yield return "-c";
        yield return "http.sslVerify=false";
    TlsDone:
        // git 自己不读 Windows 系统代理：命令里涉及 github.com 时显式指给它（按地址前缀匹配，GitLab 不受影响）。
        // 不落盘，只对这一条命令生效。
        if (usesGitHub && ctx.GitHubProxy is { Length: > 0 } proxy)
        {
            yield return "-c";
            yield return $"http.https://github.com.proxy={proxy}";
        }
    }

    /// <summary>边读 stderr 边从进度行里提取百分比；返回完整 stderr。</summary>
    private static async Task<string> ReadProgressAsync(StreamReader reader, GitRunContext ctx, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[4096];
        var lastPercent = -1;
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            sb.Append(buffer, 0, read);
            // 只保留尾部（失败提示只看末尾若干行），避免长传输把进度文本堆成几 MB
            if (sb.Length > 400_000) sb.Remove(0, 200_000);

            var tailLength = Math.Min(sb.Length, 200);
            var match = PercentPattern.Match(sb.ToString(sb.Length - tailLength, tailLength));
            if (match.Success && int.TryParse(match.Groups[1].Value, out var percent) && percent != lastPercent)
            {
                lastPercent = percent;
                ctx.Report("", percent);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// 把失败输出整理成「命令 + 退出码 + 首条原因」一行，后面跟其余关键行与排查提示
    /// （调用方把首行当摘要、其余行当明细）。
    /// </summary>
    public static string DescribeFailure(string title, GitCommandResult result)
    {
        var lines = (result.StdErr + "\n" + result.StdOut)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !IsNoise(l))
            .ToList();
        var head = $"「{title}」失败（退出码 {result.ExitCode}）";
        if (lines.Count == 0) return head;
        var text = $"{head}：{lines[0]}";
        var rest = string.Join(Environment.NewLine, lines.Skip(1).Take(11));
        if (rest.Length > 0) text += Environment.NewLine + rest;
        var hint = HintFor(string.Join('\n', lines));
        return hint.Length > 0 ? text + Environment.NewLine + "ℹ " + hint : text;
    }

    /// <summary>进度与统计行（没有诊断价值）。</summary>
    private static bool IsNoise(string line)
    {
        var text = line.StartsWith("remote: ", StringComparison.Ordinal) ? line["remote: ".Length..].Trim() : line;
        return text.StartsWith("To ", StringComparison.Ordinal)
               || text == "Done"
               || text.StartsWith("Total ", StringComparison.Ordinal)
               || text.Contains("% (", StringComparison.Ordinal)       // "Receiving objects:  45% (450/1000)…"
               || text.EndsWith(", done.", StringComparison.Ordinal);  // "remote: Enumerating objects: 12, done."
    }

    /// <summary>HTTP 401（单独匹配，避免被对象 ID 里的数字误伤）。</summary>
    private static readonly Regex HttpUnauthorizedPattern = new(@"HTTP[ /]?401\b|error: 401\b", RegexOptions.Compiled);

    /// <summary>HTTP 403。</summary>
    private static readonly Regex HttpForbiddenPattern = new(@"HTTP[ /]?403\b|error: 403\b", RegexOptions.Compiled);

    /// <summary>连不上本机的代理端口（"Failed to connect to 127.0.0.1 port 7890 …"）。</summary>
    private static readonly Regex LocalProxyDownPattern =
        new(@"Failed to connect to (?:127\.0\.0\.1|localhost|\[::1\]) port", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>按常见失败原因给中文排查提示（具体的在前：GitLab 拒绝受保护分支时响应里也带 403）。</summary>
    private static string HintFor(string text)
    {
        if (text.Contains("terminal prompts disabled", StringComparison.OrdinalIgnoreCase))
            return "需要凭据：上游是私有仓库时请在站点设置里填 GitHub 令牌；推送到 GitLab 需要站点访问令牌。";
        // GitLab 精细权限令牌的 git 侧报错（"remote: Access denied: This operation requires a fine-grained personal access token with the following project permissions: [Code: Download]."）
        // 同时带着 "Access denied" 和 403：先于下面按 401 / 403 的笼统判断，免得被说成"令牌无效"
        if (text.Contains("fine-grained", StringComparison.OrdinalIgnoreCase) && text.Contains("permissions:", StringComparison.OrdinalIgnoreCase))
            return "令牌缺 GitLab 点名的那项权限（方括号里写的）。Code: Download 是用 git 读取仓库（ls-remote / fetch）用的，"
                   + "Code: Push 是推送用的：重新生成令牌时两项都勾上，或改用 Legacy token（范围 api）。";
        if (text.Contains("Could not resolve host", StringComparison.OrdinalIgnoreCase))
            return "域名解析失败：核对地址；本机访问 GitHub 需要代理时，打开代理软件的「系统代理」或在站点设置的「GitHub 代理」里填代理地址。";
        if (LocalProxyDownPattern.IsMatch(text))
            return "系统代理指向的本机端口没有在监听（代理软件没开）：打开代理软件，"
                   + "或在站点设置的「GitHub 代理」里填 direct 改成直连。";
        if (text.Contains("Connection timed out", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Connection was reset", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Connection reset by peer", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Recv failure", StringComparison.OrdinalIgnoreCase)
            || text.Contains("unexpected disconnect", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Failed to connect", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("couldn't connect", StringComparison.OrdinalIgnoreCase))
            return "连接被重置或超时（本机直连 GitHub 被打断时很常见）：工具默认让 GitHub 请求走 Windows 系统代理——"
                   + "① 打开代理软件的「系统代理」开关后重试；② 或在站点设置的「GitHub 代理」里直接填代理地址（如 http://127.0.0.1:7890）。";
        if (text.Contains("SSL certificate problem", StringComparison.OrdinalIgnoreCase)
            || text.Contains("server certificate verification failed", StringComparison.OrdinalIgnoreCase))
            return "TLS 证书校验失败：自签名/内网证书请在站点设置里勾选「忽略 TLS 证书错误」。";
        if (text.Contains("Host key verification failed", StringComparison.OrdinalIgnoreCase))
            return "第一次用 SSH 连接这台 GitLab，需要先确认它的主机指纹：在命令行执行 ssh -T git@<GitLab 主机名> 并回答 yes，然后再试。";
        if (text.Contains("Permission denied (publickey", StringComparison.OrdinalIgnoreCase)
            || text.Contains("no more authentication methods available", StringComparison.OrdinalIgnoreCase))
            return "SSH 认证失败：本机的 SSH 密钥没有登记到 GitLab（头像 → Edit profile → Access → SSH Keys），或私钥没有加载到 ssh-agent。"
                   + "也可以在站点设置里把推送方式改回「HTTPS + 访问令牌」。";
        if (text.Contains("'lfs' is not a git command", StringComparison.OrdinalIgnoreCase))
            return "本机没有安装 git-lfs（Git for Windows 默认自带）：安装后重试，或在站点设置里关掉「同步 Git LFS 对象」。";
        if (text.Contains("protected branch", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not allowed to upload code", StringComparison.OrdinalIgnoreCase)
            || text.Contains("pre-receive hook declined", StringComparison.OrdinalIgnoreCase))
            return "GitLab 服务器端拒绝了这次推送：常见原因是受保护分支（要维护者及以上且允许强推）、推送规则，或项目禁止改写历史。";
        if (HttpUnauthorizedPattern.IsMatch(text)
            || text.Contains("Access denied", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Invalid username or token", StringComparison.OrdinalIgnoreCase))
            return "认证被拒（401）：令牌无效或已过期，或者这个地址用的是账号密码——GitHub / GitLab 的 git 操作必须用访问令牌。";
        if (HttpForbiddenPattern.IsMatch(text))
            return "权限不足（403）：令牌有效但不能推送。依次检查："
                   + "① 访问令牌范围要含 api 或 write_repository（read_api / read_repository 是只读的）"
                   + "② 账号在该项目至少是开发者 ③ 目标分支若受保护则需要维护者"
                   + " ④ 群组启用了 SSO 强制时，先在浏览器登录一次";
        if (text.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return "仓库不存在或无权访问：核对上游地址与访问权限。";
        return "";
    }

    /// <summary>解析 ls-remote 输出：引用名 → 对象 ID（只留分支与标签，忽略 HEAD 与 peeled 行）。</summary>
    public static Dictionary<string, string> ParseLsRemote(string output)
    {
        var refs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var tab = line.IndexOf('\t');
            if (tab < 0) continue;
            var oid = line[..tab];
            if (oid.Length is not (40 or 64)) continue;
            var name = line[(tab + 1)..];
            if (name.EndsWith("^{}", StringComparison.Ordinal)) continue;
            if (name.StartsWith("refs/heads/", StringComparison.Ordinal) || name.StartsWith("refs/tags/", StringComparison.Ordinal))
                refs[name] = oid;
        }
        return refs;
    }

    /// <summary>解析 push --porcelain 的引用结果行：标志（' ' 快进 / '+' 强推 / '*' 新建 / '-' 删除 / '!' 失败）、目标引用、摘要。</summary>
    public static List<(char Flag, string To, string Summary)> ParsePushPorcelain(string output)
    {
        var results = new List<(char, string, string)>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var parts = line.Split('\t');
            if (parts.Length < 3 || parts[0].Length != 1) continue;
            var colon = parts[1].IndexOf(':');
            if (colon < 0) continue;
            results.Add((parts[0][0], parts[1][(colon + 1)..], parts[2].Trim()));
        }
        return results;
    }
}
