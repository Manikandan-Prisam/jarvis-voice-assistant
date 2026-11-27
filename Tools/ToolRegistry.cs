using System.Globalization;
using System.Text.Json.Nodes;
using Jarvis.Voice;

namespace Jarvis.Tools;

public sealed record ToolContext(Config Config, Speaker Speaker, IUserChannel Channel, MemoryStore Memory);

public sealed class Tool
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public JsonObject Parameters { get; init; } = Schema.Of();
    public required Func<JsonObject, Task<string>> Run { get; init; }

    /// <summary>Return a question to ask before running (e.g. shutdown), or null to run straight away.</summary>
    public Func<JsonObject, string?>? Confirm { get; init; }

    /// <summary>
    /// Safety guard against small models picking the wrong tool: the tool only runs if the user's
    /// request contains one of these words (e.g. type_text needs "type" or "write").
    /// </summary>
    public string[]? RequireUserWords { get; init; }
}

/// <summary>All actions Jarvis can perform. Add new tools in the *Tools.cs files.</summary>
public sealed class ToolRegistry(ToolContext ctx)
{
    private readonly Dictionary<string, Tool> _tools = new(StringComparer.OrdinalIgnoreCase);
    private JsonArray? _schemas;

    public static ToolRegistry CreateDefault(ToolContext ctx)
    {
        var registry = new ToolRegistry(ctx);
        SystemTools.Register(registry, ctx);
        WebTools.Register(registry, ctx);
        ProductivityTools.Register(registry, ctx);
        return registry;
    }

    public void Add(Tool tool)
    {
        _tools[tool.Name] = tool;
        _schemas = null;
    }

    public IEnumerable<string> Names => _tools.Keys;

    public JsonArray Schemas => _schemas ??= new JsonArray(_tools.Values.Select(t => (JsonNode)new JsonObject
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = t.Name,
            ["description"] = t.Description,
            ["parameters"] = t.Parameters.DeepClone(),
        },
    }).ToArray());

    public async Task<string> ExecuteAsync(string name, JsonObject args, string userRequest)
    {
        if (!_tools.TryGetValue(name, out var tool))
            return $"Error: there is no tool called '{name}'. Available tools: {string.Join(", ", _tools.Keys)}.";

        if (tool.RequireUserWords is { } words &&
            !words.Any(w => userRequest.Contains(w, StringComparison.OrdinalIgnoreCase)))
            return $"Not executed: the user did not ask for {name}. Do not use this tool; answer the user's request directly instead.";

        try
        {
            var question = tool.Confirm?.Invoke(args);
            if (question is not null && !await ctx.Channel.ConfirmAsync(question))
                return "The user said no, so nothing was done.";

            return await tool.Run(args);
        }
        catch (Exception ex)
        {
            return "Error: " + ex.Message;
        }
    }
}

/// <summary>Helpers to build JSON-schema parameter definitions.</summary>
public static class Schema
{
    public static JsonObject Of(params (string Name, string Type, string Description, bool Required)[] props)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var p in props)
        {
            properties[p.Name] = new JsonObject { ["type"] = p.Type, ["description"] = p.Description };
            if (p.Required) required.Add(p.Name);
        }
        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required };
    }
}

/// <summary>Lenient argument readers (small models often send numbers as strings and vice versa).</summary>
public static class Args
{
    public static string Str(this JsonObject args, string key, string fallback = "")
    {
        if (!args.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s.Trim();
        return node.ToJsonString().Trim('"').Trim();
    }

    public static double Num(this JsonObject args, string key, double fallback) =>
        double.TryParse(args.Str(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    public static int Int(this JsonObject args, string key, int fallback) => (int)Math.Round(args.Num(key, fallback));

    public static bool Bool(this JsonObject args, string key) =>
        args.Str(key).ToLowerInvariant() is "true" or "yes" or "1";
}
