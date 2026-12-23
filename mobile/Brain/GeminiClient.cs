using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using JarvisMobile.Core;

namespace JarvisMobile.Brain;

/// <summary>
/// Google Gemini REST API (generateContent with function calling), hardened for the free tier:
/// - Default model is Flash-Lite: answers in ~1-3 s and has a far bigger free quota than Flash
///   (measured 2026-12-05: Flash = 20 requests/day/model, and its "thinking" can take 60 s+).
/// - Free quotas are per model, so when one model is out of quota (429), busy (5xx) or slow,
///   the request automatically moves on to the next model the key can use.
/// </summary>
public sealed class GeminiClient
{
    public const string DefaultModel = "gemini-flash-lite-latest";

    private readonly HttpClient _http;

    /// <param name="timeout">Per-request limit (default 25 s; audio transcription needs longer - measured 40+ s on 2026-12-15).</param>
    public GeminiClient(TimeSpan? timeout = null) =>
        _http = Net.CreateClient(timeout ?? TimeSpan.FromSeconds(25), new Uri("https://generativelanguage.googleapis.com/v1beta/"));

    // Shared across instances (settings test + main page) for the app's lifetime.
    private static readonly Dictionary<string, DateTime> UnavailableUntil = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Missing = new(StringComparer.OrdinalIgnoreCase);
    private static List<string>? _modelList;
    private static string? _lastGoodModel;

    public static string? LastUsedModel { get; private set; }

    /// <summary>Sends the conversation; returns the model's "content" object (parts with text and/or functionCall).</summary>
    public async Task<JsonObject> GenerateAsync(string apiKey, string systemPrompt, JsonArray contents, JsonArray functionDeclarations, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = systemPrompt }) },
            ["contents"] = contents,
            // DeepClone: the declarations array is cached and reused - a JsonNode can only have one parent.
            ["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = functionDeclarations.DeepClone() }),
            ["generationConfig"] = new JsonObject { ["temperature"] = 0.4 },
        };
        if (functionDeclarations.Count == 0) body.Remove("tools");   // an empty tool list is rejected
        var payload = body.ToJsonString();

        HttpStatusCode lastStatus = 0;
        JsonNode? lastJson = null;
        var tried = 0;

        await foreach (var model in CandidatesAsync(apiKey, ct))
        {
            if (++tried > 6) break;

            HttpStatusCode status;
            JsonNode? json;
            try
            {
                (status, json) = await PostAsync(apiKey, model, payload, ct);
            }
            catch (Exception ex) when (Net.IsNetworkError(ex, ct))
            {
                // Too slow / connection trouble with this model: give it a short break and try the next one.
                Net.Log($"{model}: {ex.GetType().Name} - trying next model");
                UnavailableUntil[model] = DateTime.UtcNow.AddMinutes(2);
                lastStatus = HttpStatusCode.GatewayTimeout;
                continue;
            }

            if (status == HttpStatusCode.OK)
            {
                _lastGoodModel = LastUsedModel = model;
                return ExtractContent(json);
            }

            lastStatus = status;
            lastJson = json;
            Net.Log($"{model}: HTTP {(int)status} {json?["error"]?["message"]?.ToString()?[..Math.Min(120, json?["error"]?["message"]?.ToString()?.Length ?? 0)]}");

            switch (status)
            {
                case HttpStatusCode.NotFound:
                    Missing.Add(model);             // retired / not available for this key
                    continue;
                case HttpStatusCode.TooManyRequests:
                    UnavailableUntil[model] = DateTime.UtcNow.Add(QuotaWait(json));
                    continue;
                case HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError
                    or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout:
                    UnavailableUntil[model] = DateTime.UtcNow.AddMinutes(1);
                    continue;
                default:
                    throw new InvalidOperationException(FriendlyError(status, json));   // bad key, bad request...
            }
        }

        throw new InvalidOperationException(FriendlyError(lastStatus, lastJson));
    }

    /// <summary>Quick check used by the Settings page.</summary>
    public async Task<string> TestAsync(string apiKey, CancellationToken ct)
    {
        var contents = new JsonArray(new JsonObject
        {
            ["role"] = "user",
            ["parts"] = new JsonArray(new JsonObject { ["text"] = "Reply with exactly: Systems online." }),
        });
        var content = await GenerateAsync(apiKey, "You are a test.", contents, [], ct);
        return $"{content["parts"]?[0]?["text"]?.ToString()?.Trim()}  (model: {LastUsedModel})";
    }

    // ---------------- internals ----------------

    /// <summary>Models to try, best first: last one that worked, the configured one, then Lite models, then full Flash.</summary>
    private async IAsyncEnumerable<string> CandidatesAsync(string apiKey, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Usable(string m) => !Missing.Contains(m) && !(UnavailableUntil.TryGetValue(m, out var until) && until > DateTime.UtcNow) && seen.Add(m);

        foreach (var m in new[] { _lastGoodModel, AppSettings.Model, DefaultModel })
            if (!string.IsNullOrWhiteSpace(m) && Usable(m)) yield return m;

        foreach (var m in await ModelListAsync(apiKey, ct))
            if (Usable(m)) yield return m;
    }

    private async Task<List<string>> ModelListAsync(string apiKey, CancellationToken ct)
    {
        if (_modelList is not null) return _modelList;
        try
        {
            using var resp = await Net.SendAsync(_http, () =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, "models?pageSize=200");
                req.Headers.Add("x-goog-api-key", apiKey);
                return req;
            }, ct, maxAttempts: 2);
            if (!resp.IsSuccessStatusCode) return [];
            var models = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?["models"] as JsonArray ?? [];

            string[] skip = ["image", "tts", "live", "audio", "embedding", "thinking", "vision", "omni", "8b"];
            _modelList = models
                .Where(m => m?["supportedGenerationMethods"] is JsonArray methods && methods.Any(x => x?.ToString() == "generateContent"))
                .Select(m => m!["name"]!.ToString().Replace("models/", ""))
                .Where(n => n.StartsWith("gemini-") && n.Contains("flash") && !skip.Any(n.Contains))
                .Select(n => (Name: n, Lite: n.Contains("lite"), Stable: !n.Contains("preview") && !n.Contains("exp"),
                              Latest: n.EndsWith("-latest"), Version: Version(n)))
                .OrderByDescending(x => x.Lite)       // Lite first: fast + bigger free quota
                .ThenByDescending(x => x.Stable)
                .ThenByDescending(x => x.Latest)
                .ThenByDescending(x => x.Version)
                .Select(x => x.Name)
                .ToList();
            return _modelList;
        }
        catch (Exception ex) when (Net.IsNetworkError(ex, ct))
        {
            return [];
        }

        static double Version(string name) =>
            Regex.Match(name, @"gemini-(\d+(\.\d+)?)") is { Success: true } m &&
            double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private async Task<(HttpStatusCode, JsonNode?)> PostAsync(string apiKey, string model, string payload, CancellationToken ct)
    {
        using var resp = await Net.SendAsync(_http, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"models/{model}:generateContent")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("x-goog-api-key", apiKey);
            return req;
        }, ct, maxAttempts: 2);
        var text = await resp.Content.ReadAsStringAsync(ct);
        JsonNode? result = null;
        try { result = JsonNode.Parse(text); } catch { /* non-JSON error page */ }
        return (resp.StatusCode, result);
    }

    private static JsonObject ExtractContent(JsonNode? json)
    {
        var candidate = json?["candidates"]?[0];
        if (candidate?["content"] is JsonObject content && content["parts"] is JsonArray { Count: > 0 })
            return (JsonObject)content.DeepClone();

        var reason = candidate?["finishReason"]?.ToString() ?? json?["promptFeedback"]?["blockReason"]?.ToString() ?? "unknown";
        return new JsonObject
        {
            ["role"] = "model",
            ["parts"] = new JsonArray(new JsonObject { ["text"] = $"I'm afraid I can't answer that one (reason: {reason})." }),
        };
    }

    /// <summary>How long a 429'd model should rest: per-day quotas until Google's reset, per-minute quotas a minute.</summary>
    private static TimeSpan QuotaWait(JsonNode? json)
    {
        var details = json?["error"]?["details"] as JsonArray;
        var perDay = details?.Any(d => d?["violations"] is JsonArray v && v.Any(x => x?["quotaId"]?.ToString()?.Contains("PerDay") == true)) == true;
        var retry = details?.Select(d => d?["retryDelay"]?.ToString()).FirstOrDefault(s => s is not null);
        if (retry is not null && double.TryParse(retry.TrimEnd('s'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds))
            return TimeSpan.FromSeconds(Math.Clamp(seconds, 10, 86400));
        return perDay ? TimeSpan.FromHours(12) : TimeSpan.FromMinutes(1);
    }

    private static string FriendlyError(HttpStatusCode status, JsonNode? json)
    {
        var message = json?["error"]?["message"]?.ToString() ?? status.ToString();
        return status switch
        {
            0 => "I couldn't find a Gemini model that works with this API key.",
            HttpStatusCode.BadRequest when message.Contains("API key", StringComparison.OrdinalIgnoreCase)
                => "Your Gemini API key is not valid. Please check it in Settings.",
            HttpStatusCode.TooManyRequests
                => "Today's free Gemini limit is used up on every model I can reach. It resets around 1:30 PM India time - or add billing to your Google AI Studio project for more.",
            HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                => "Google's Gemini servers are very busy right now. Please try again in a minute.",
            HttpStatusCode.GatewayTimeout => "Gemini is answering too slowly right now. Please try again in a minute.",
            HttpStatusCode.Forbidden => "Gemini refused the request (permission or region). " + message,
            _ => $"Gemini error {(int)status}: {message}",
        };
    }
}
