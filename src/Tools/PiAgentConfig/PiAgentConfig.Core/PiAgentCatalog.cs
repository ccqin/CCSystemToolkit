namespace PiAgentConfig.Core;

/// <summary>
/// 一个 Pi 子代理的定义（来自 agent 定义文件的 YAML frontmatter）。
/// 只取配置模型 / 思考深度时用得上的字段；不读正文提示词，不读任何凭据。
/// </summary>
public sealed record PiAgentDescriptor(
    string Name,
    string Description,
    string? DeclaredThinking,
    IReadOnlyList<string> Tools,
    string? AcceptanceRole,
    string? Source,
    string? RunnerType,
    string? RunnerCommand,
    bool IsBuiltIn)
{
    /// <summary>外部 CLI 代理（claude-code / codex-exec / cursor-agent 这类）：模型与思考深度由它自己的 CLI 决定，Pi 的覆盖对它无效。</summary>
    public bool IsExternalCli => string.Equals(RunnerType, "external-cli", StringComparison.OrdinalIgnoreCase);

    /// <summary>模型下拉、思考深度下拉是否值得配置（外部 CLI 代理配置了也不生效）。</summary>
    public bool SupportsModelOverride => !IsExternalCli;

    /// <summary>会写文件的角色（acceptanceRole: writer，或工具里有 edit / write）。只用于显示与 AI 分析，不作为安全依据。</summary>
    public bool CanWrite =>
        string.Equals(AcceptanceRole, "writer", StringComparison.OrdinalIgnoreCase) ||
        Tools.Any(tool => string.Equals(tool, "edit", StringComparison.OrdinalIgnoreCase) || string.Equals(tool, "write", StringComparison.OrdinalIgnoreCase));

    /// <summary>一句话摘要：外部 CLI 的写明模型由谁决定；普通角色写权限（只读 / 可写）。</summary>
    public string RoleNote => IsExternalCli
        ? $"外部 CLI（{RunnerCommand ?? RunnerType}）：模型与思考深度由该 CLI 决定，这里的覆盖不生效"
        : CanWrite ? "可写：实现任务、修改文件" : "只读：探索、审查、研究";

    /// <summary>给 AI 分析用的紧凑说明（不含正文提示词）。</summary>
    public string ToAnalysisText() =>
        $"- name: {Name}\n  description: {Description}\n  thinking(定义里声明): {DeclaredThinking ?? "未指定"}\n  tools: {(Tools.Count == 0 ? "未指定" : string.Join(", ", Tools))}\n  acceptanceRole: {AcceptanceRole ?? "未指定"}" +
        (IsExternalCli ? $"\n  runner: external-cli ({RunnerCommand ?? "?"})，模型/深度由该 CLI 决定" : "");
}

public sealed class PiAgentCatalog
{
    private static readonly IReadOnlyDictionary<string, string> BuiltInDescriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["scout"] = "快速探索代码库并整理交接所需的上下文。",
        ["worker"] = "实现任务、修改文件并运行验证。",
        ["reviewer"] = "只读审查代码、计划和变更，检查风险与测试覆盖。",
        ["oracle"] = "对复杂问题和架构决策提供第二意见，指出假设与风险。",
        ["researcher"] = "搜索资料与文档，整理有来源的研究结论。",
        ["delegate"] = "轻量通用委派，接近父代理的行为。",
        ["evidence-auditor"] = "独立核查研究结论是否有来源证据支持。"
    };

    private static readonly string[] BuiltInNames = ["scout", "worker", "reviewer", "oracle", "researcher", "delegate", "evidence-auditor"];

    /// <summary>Pi 的 agent 目录：环境变量 PI_CODING_AGENT_DIR 优先，否则 ~/.pi/agent。</summary>
    public static string AgentDirectory
    {
        get
        {
            var agentDir = Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR");
            if (string.IsNullOrWhiteSpace(agentDir)) agentDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".pi", "agent");
            return agentDir;
        }
    }

    /// <summary>按优先级从低到高列出定义文件根目录（后读到的覆盖先读到的）。</summary>
    public static IReadOnlyList<string> DefinitionRoots(string projectDirectory) =>
    [
        Path.Combine(AgentDirectory, "npm", "node_modules", "pi-subagents", "agents"),
        Path.Combine(AgentDirectory, "extensions", "subagent", "agents"),
        Path.Combine(AgentDirectory, "agents"),
        Path.Combine(projectDirectory, ".agents"),
        Path.Combine(projectDirectory, ".pi", "agents")
    ];

    public IReadOnlyList<PiAgentDescriptor> GetAgents(string projectDirectory, IEnumerable<string>? configuredRoles = null)
    {
        var agents = BuiltInNames.ToDictionary(name => name, name => new PiAgentDescriptor(name, BuiltInDescriptions[name], null, [], null, "内置", null, null, true), StringComparer.OrdinalIgnoreCase);
        foreach (var root in DefinitionRoots(projectDirectory)) ReadDefinitions(root, agents);
        if (configuredRoles is not null)
        {
            foreach (var role in configuredRoles.Where(role => !string.IsNullOrWhiteSpace(role)))
                if (!agents.ContainsKey(role)) agents[role] = new PiAgentDescriptor(role, "未找到该代理的定义文件；可配置其模型和 thinking 覆盖。", null, [], null, "仅配置里出现", null, null, false);
        }
        // 可配置模型的排前面，外部 CLI 的排后面；各自按名字排序
        return agents.Values
            .OrderBy(agent => agent.IsExternalCli ? 1 : 0)
            .ThenBy(agent => agent.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void ReadDefinitions(string root, Dictionary<string, PiAgentDescriptor> agents)
    {
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories))
            {
                if (file.EndsWith(".chain.md", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var descriptor = ParseDefinition(file);
                    if (descriptor is not null) agents[descriptor.Name] = descriptor;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>解析 YAML frontmatter。只认顶层的 `key: value` 和一层缩进的 `runner:` 子键，不引入 YAML 库。</summary>
    /// <summary>解析一份 agent 定义文件的 frontmatter（纯函数，供测试台直接调用）。</summary>
    public static PiAgentDescriptor? ParseDefinition(string path)
    {
        string[] lines;
        try { lines = File.ReadAllLines(path); }
        catch (IOException) { return null; }
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var nested = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? section = null;
        if (lines.Length == 0 || lines[0].Trim() != "---") return null;
        for (var index = 1; index < lines.Length; index++)
        {
            var raw = lines[index];
            var line = raw.Trim();
            if (line == "---") break;
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var indented = raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t');
            var separator = line.IndexOf(':');
            if (separator < 0) continue;
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (!indented)
            {
                section = value.Length == 0 ? key : null;
                if (value.Length != 0) fields[key] = Unquote(value);
            }
            else if (section is not null) nested[section + "." + key] = Unquote(value);
        }
        if (!fields.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)) return null;
        var description = fields.TryGetValue("description", out var d) && !string.IsNullOrWhiteSpace(d) ? d
            : BuiltInDescriptions.TryGetValue(name, out var known) ? known : "此代理由 Pi 的 agent 定义文件提供。";
        var tools = fields.TryGetValue("tools", out var t) && !string.IsNullOrWhiteSpace(t)
            ? t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToArray() : [];
        fields.TryGetValue("thinking", out var thinking);
        thinking = string.IsNullOrWhiteSpace(thinking) ? null : thinking;
        fields.TryGetValue("acceptanceRole", out var role);
        role = string.IsNullOrWhiteSpace(role) ? null : role;
        nested.TryGetValue("runner.type", out var runnerType);
        runnerType = string.IsNullOrWhiteSpace(runnerType) ? null : runnerType;
        nested.TryGetValue("runner.command", out var command);
        command = string.IsNullOrWhiteSpace(command) ? null : command;
        var source = DescribeSource(path);
        return new PiAgentDescriptor(name, description, thinking, tools, role, source, runnerType, command, false);
    }

    private static string DescribeSource(string path)
    {
        var agentsRoot = Path.Combine(AgentDirectory, "npm", "node_modules", "pi-subagents", "agents");
        if (path.StartsWith(agentsRoot, StringComparison.OrdinalIgnoreCase)) return "pi-subagents 包";
        if (path.StartsWith(Path.Combine(AgentDirectory, "extensions", "subagent", "agents"), StringComparison.OrdinalIgnoreCase)) return "subagent 扩展";
        if (path.StartsWith(Path.Combine(AgentDirectory, "agents"), StringComparison.OrdinalIgnoreCase)) return "用户 agent 目录";
        if (path.Contains($"{Path.DirectorySeparatorChar}.agents{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) return "项目 .agents";
        if (path.Contains($"{Path.DirectorySeparatorChar}.pi{Path.DirectorySeparatorChar}agents", StringComparison.Ordinal)) return "项目 .pi/agents";
        return Path.GetFileName(Path.GetDirectoryName(path)) ?? "定义文件";
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            return value[1..^1];
        return value;
    }
}
