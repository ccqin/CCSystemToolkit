using System.Text.Json;
using System.Text.Json.Nodes;

namespace PiAgentConfig.Core;

public sealed class PiSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public string GlobalPath => Path.Combine(PiAgentCatalog.AgentDirectory, "settings.json");

    public string GetProjectPath(string projectDirectory) => Path.Combine(projectDirectory, ".pi", "settings.json");

    public JsonObject Load(bool project, string projectDirectory)
    {
        var path = project ? GetProjectPath(projectDirectory) : GlobalPath;
        if (!File.Exists(path)) return new JsonObject();
        return JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("Pi 配置必须是 JSON 对象。");
    }

    public void Save(bool project, string projectDirectory, JsonObject settings)
    {
        var path = project ? GetProjectPath(projectDirectory) : GlobalPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, settings.ToJsonString(Options));
        File.Move(temp, path, true);
    }

    public static string? GetModel(JsonObject settings, string role)
    {
        var subagents = settings["subagents"] as JsonObject;
        if (string.Equals(role, "default", StringComparison.Ordinal)) return subagents?["defaultModel"]?.GetValue<string>();
        return (subagents?["agentOverrides"] as JsonObject)?[role]?["model"]?.GetValue<string>();
    }

    public static string? GetThinking(JsonObject settings, string role)
    {
        JsonNode? node = string.Equals(role, "default", StringComparison.Ordinal)
            ? (settings["subagents"] as JsonObject)?["defaultThinking"]
            : ((settings["subagents"] as JsonObject)?["agentOverrides"] as JsonObject)?[role]?["thinking"];
        if (node is JsonValue value && value.TryGetValue<bool>(out var boolean)) return boolean ? "true" : "false";
        return node?.GetValue<string>();
    }

    public static void SetThinking(JsonObject settings, string role, string? thinking)
    {
        var subagents = settings["subagents"] as JsonObject;
        if (subagents is null) settings["subagents"] = subagents = new JsonObject();
        if (string.Equals(role, "default", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(thinking)) subagents.Remove("defaultThinking");
            else if (thinking == "false") subagents["defaultThinking"] = false;
            else subagents["defaultThinking"] = thinking;
            return;
        }

        var overrides = subagents["agentOverrides"] as JsonObject;
        if (string.IsNullOrWhiteSpace(thinking))
        {
            var existing = overrides?[role] as JsonObject;
            existing?.Remove("thinking");
            if (existing is { Count: 0 }) overrides?.Remove(role);
            return;
        }
        if (overrides is null) subagents["agentOverrides"] = overrides = new JsonObject();
        var agent = overrides[role] as JsonObject;
        if (agent is null) overrides[role] = agent = new JsonObject();
        if (thinking == "false") agent["thinking"] = false;
        else agent["thinking"] = thinking;
    }

    public static void SetModel(JsonObject settings, string role, string? model)
    {
        var subagents = settings["subagents"] as JsonObject;
        if (subagents is null) settings["subagents"] = subagents = new JsonObject();
        if (string.Equals(role, "default", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(model)) subagents.Remove("defaultModel");
            else subagents["defaultModel"] = model;
            return;
        }
        else
        {
            var overrides = subagents["agentOverrides"] as JsonObject;
            if (string.IsNullOrWhiteSpace(model))
            {
                var existing = overrides?[role] as JsonObject;
                existing?.Remove("model");
                if (existing is { Count: 0 }) overrides?.Remove(role);
                return;
            }
            if (overrides is null) subagents["agentOverrides"] = overrides = new JsonObject();
            var agent = overrides[role] as JsonObject;
            if (agent is null) overrides[role] = agent = new JsonObject();
            agent["model"] = model;
        }
    }
}
