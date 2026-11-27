using System.Text;
using System.Text.Json.Nodes;

namespace Jarvis.Brain;

/// <summary>Minimal client for Ollama's /api/chat with tool calling.</summary>
public sealed class OllamaClient(Config config)
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri(config.OllamaUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(3) };

    public bool ShowTimings { get; set; }

    public async Task<bool> IsAliveAsync()
    {
        try { return (await _http.GetAsync("api/tags")).IsSuccessStatusCode; }
        catch { return false; }
    }

    public async Task<bool> HasModelAsync()
    {
        var json = JsonNode.Parse(await _http.GetStringAsync("api/tags"));
        var wanted = config.Model.Contains(':') ? config.Model : config.Model + ":latest";
        return json?["models"]?.AsArray().Any(m =>
            string.Equals(m?["name"]?.GetValue<string>(), wanted, StringComparison.OrdinalIgnoreCase)) == true;
    }

    /// <summary>Sends the conversation; returns the assistant "message" object (content and/or tool_calls).</summary>
    public async Task<JsonObject> ChatAsync(JsonArray messages, JsonArray? tools, CancellationToken ct, int maxTokens = 300)
    {
        var body = new JsonObject
        {
            ["model"] = config.Model,
            ["messages"] = messages,
            ["stream"] = false,
            ["keep_alive"] = "30m",
            // num_predict caps the reply length so a confused model can't ramble for minutes.
            // num_ctx 4096 keeps memory use down (your RAM is tight), which also keeps it faster.
            ["options"] = new JsonObject { ["temperature"] = 0.2, ["num_ctx"] = 4096, ["num_predict"] = maxTokens },
        };
        if (tools is { Count: > 0 }) body["tools"] = tools.DeepClone();

        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync("api/chat", content, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Ollama returned {(int)resp.StatusCode}: {text}");

        var json = JsonNode.Parse(text);
        if (ShowTimings)
        {
            static double Sec(JsonNode? n) => (n?.GetValue<long>() ?? 0) / 1e9;
            Ui.Info($"   brain: read {json?["prompt_eval_count"]} tokens in {Sec(json?["prompt_eval_duration"]):0.0}s, " +
                    $"wrote {json?["eval_count"]} tokens in {Sec(json?["eval_duration"]):0.0}s (total {Sec(json?["total_duration"]):0.0}s)");
        }
        return json?["message"]?.AsObject()
               ?? throw new InvalidOperationException("Ollama returned no message.");
    }
}
