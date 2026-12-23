using System.Globalization;
using System.Text.Json.Nodes;

namespace JarvisMobile.Tools;

/// <summary>Everything a tool needs: asking the user to confirm, and long-term memory.</summary>
public sealed record ToolContext(Func<string, Task<bool>> Confirm, Core.MemoryStore Memory);

public sealed class Tool
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public (string Name, string Type, string Description, bool Required)[] Parameters { get; init; } = [];
    public required Func<JsonObject, Task<string>> Run { get; init; }
}

/// <summary>All the phone skills Jarvis can use. Register new ones in the *Tools.cs files.</summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, Tool> _tools = new(StringComparer.OrdinalIgnoreCase);
    private JsonArray? _declarations;

    public static ToolRegistry Create(ToolContext ctx)
    {
        var r = new ToolRegistry();
        PhoneTools.Register(r, ctx);
        DeviceTools.Register(r, ctx);
        WebTools.Register(r, ctx);
        return r;
    }

    public void Add(Tool tool)
    {
        _tools[tool.Name] = tool;
        _declarations = null;
    }

    public int Count => _tools.Count;

    /// <summary>Gemini "functionDeclarations" (OpenAPI-style schema).</summary>
    public JsonArray Declarations => _declarations ??= new JsonArray(_tools.Values.Select(t =>
    {
        var decl = new JsonObject { ["name"] = t.Name, ["description"] = t.Description };
        if (t.Parameters.Length > 0)
        {
            var props = new JsonObject();
            var required = new JsonArray();
            foreach (var p in t.Parameters)
            {
                props[p.Name] = new JsonObject { ["type"] = p.Type, ["description"] = p.Description };
                if (p.Required) required.Add(p.Name);
            }
            decl["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = required };
        }
        return (JsonNode)decl;
    }).ToArray());

    public async Task<string> ExecuteAsync(string name, JsonObject args)
    {
        if (!_tools.TryGetValue(name, out var tool)) return $"Error: unknown function '{name}'.";
        try
        {
            // Android APIs (intents, permissions, dialogs) must run on the UI thread.
            return await MainThread.InvokeOnMainThreadAsync(() => tool.Run(args));
        }
        catch (Exception ex)
        {
            return "Error: " + ex.Message;
        }
    }
}

/// <summary>Lenient argument readers - models sometimes send numbers as strings.</summary>
public static class Args
{
    public static string Str(this JsonObject a, string key, string fallback = "")
    {
        if (!a.TryGetPropertyValue(key, out var n) || n is null) return fallback;
        if (n is JsonValue v && v.TryGetValue<string>(out var s)) return s.Trim();
        return n.ToJsonString().Trim('"').Trim();
    }

    public static double Num(this JsonObject a, string key, double fallback) =>
        double.TryParse(a.Str(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    public static int Int(this JsonObject a, string key, int fallback) => (int)Math.Round(a.Num(key, fallback));

    public static bool Bool(this JsonObject a, string key, bool fallback = false) =>
        a.Str(key).ToLowerInvariant() switch { "true" or "yes" or "on" or "1" => true, "false" or "no" or "off" or "0" => false, _ => fallback };
}
