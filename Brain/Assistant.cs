using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Tools;

namespace Jarvis.Brain;

/// <summary>
/// The "brain": keeps the conversation, asks the LLM what to do, runs the tools it picks,
/// and feeds results back until the LLM gives a final spoken answer.
/// </summary>
public sealed class Assistant(Config config, OllamaClient ollama, ToolRegistry tools, MemoryStore memory)
{
    private const int MaxHistoryMessages = 16;
    private const int MaxToolRounds = 5;

    private readonly List<JsonObject> _history = [];

    public async Task<string> HandleAsync(string userText, CancellationToken ct)
    {
        _history.Add(Message("user", userText));
        var seenCalls = new HashSet<string>();

        for (int round = 0; round < MaxToolRounds; round++)
        {
            var reply = await ollama.ChatAsync(BuildMessages(), tools.Schemas, ct);
            var content = reply["content"]?.GetValue<string>() ?? "";
            var calls = ExtractToolCalls(reply, content);

            if (calls.Count == 0)
                return Finish(content);

            // Small models sometimes repeat the same call forever - stop and summarise instead.
            if (calls.All(c => !seenCalls.Add(c.Name + c.Args.ToJsonString())))
                break;

            _history.Add(new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = content,
                ["tool_calls"] = reply["tool_calls"]?.DeepClone(),
            });

            foreach (var (name, args) in calls)
            {
                Ui.Tool($"{name} {args.ToJsonString()}");
                var result = await tools.ExecuteAsync(name, args, userText);
                Ui.Tool($"→ {Shorten(result, 200)}");
                _history.Add(new JsonObject { ["role"] = "tool", ["tool_name"] = name, ["content"] = result });
            }
        }

        // Ask for a final answer with tools disabled.
        var final = await ollama.ChatAsync(BuildMessages(), null, ct);
        return Finish(final["content"]?.GetValue<string>() ?? "");
    }

    /// <summary>
    /// Loads the model and pre-reads the system prompt + tool list, so the first real request is fast.
    /// (Ollama reuses the already-read beginning of the prompt as long as it doesn't change.)
    /// </summary>
    public async Task WarmUpAsync(CancellationToken ct)
    {
        var messages = new JsonArray { Message("system", SystemPrompt()), Message("user", "hello") };
        await ollama.ChatAsync(messages, tools.Schemas, ct, maxTokens: 1);
    }

    /// <summary>Adds an exchange handled by QuickCommands, so follow-ups like "close it" have context.</summary>
    public void RecordExchange(string userText, string reply)
    {
        _history.Add(Message("user", userText));
        _history.Add(Message("assistant", reply));
        TrimHistory();
    }

    private string Finish(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) content = $"Done, {config.UserTitle}.";
        _history.Add(Message("assistant", content));
        TrimHistory();
        return content;
    }

    private JsonArray BuildMessages()
    {
        var arr = new JsonArray { Message("system", SystemPrompt()) };
        foreach (var m in _history) arr.Add(m.DeepClone());
        return arr;
    }

    private string SystemPrompt()
    {
        var sb = new StringBuilder();
        var who = string.IsNullOrWhiteSpace(config.UserName) ? "the user" : config.UserName;
        sb.AppendLine($"""
            You are J.A.R.V.I.S. (Just A Rather Very Intelligent System), the personal AI assistant of {who}, running on their Windows PC.
            Personality: calm, confident, loyal, with dry British wit, like Tony Stark's JARVIS. Address the user as "{config.UserTitle}".

            Rules:
            - Your replies are SPOKEN ALOUD. Keep them short: one to three sentences. Plain text only - no markdown, lists, code blocks or emojis.
            - When the user asks you to DO something on the computer, or asks for live information (time, weather, news, facts, system status), call the matching tool.
            - For greetings, small talk, jokes or general knowledge you already know, just answer directly WITHOUT calling any tool.
            - Never invent tool results. If a tool returns an error, briefly tell the user what went wrong.
            - If no dedicated tool fits (Wi-Fi, Bluetooth, brightness fallback, files, Windows settings, installed programs...), use run_powershell with a safe, correct PowerShell command.
            - After an action succeeds, confirm it briefly, e.g. "Chrome is open, {config.UserTitle}."
            - If the user tells you something personal worth keeping (name, preferences, birthdays...), call remember.

            - For the current time, use get_datetime.

            Today's date: {DateTime.Now:dddd, d MMMM yyyy}.
            """);
        // NOTE: keep this prompt stable (no clock time etc.) - Ollama can then reuse it between requests, which is much faster.

        var facts = memory.Facts;
        if (facts.Count > 0)
        {
            sb.AppendLine("Things you remember about the user:");
            foreach (var f in facts) sb.AppendLine("- " + f);
        }
        return sb.ToString();
    }

    /// <summary>Reads native tool_calls, or a JSON tool call that a small model wrote as plain text.</summary>
    private static List<(string Name, JsonObject Args)> ExtractToolCalls(JsonObject reply, string content)
    {
        var calls = new List<(string, JsonObject)>();

        if (reply["tool_calls"] is JsonArray native)
        {
            foreach (var call in native)
            {
                var fn = call?["function"];
                var name = fn?["name"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name)) continue;
                calls.Add((name, ParseArgs(fn?["arguments"])));
            }
            return calls;
        }

        var trimmed = content.Trim().Trim('`').Trim();
        if (trimmed.StartsWith("json", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[4..].Trim();
        if (trimmed.StartsWith('{') && trimmed.Contains("\"name\""))
        {
            try
            {
                var obj = JsonNode.Parse(trimmed)?.AsObject();
                var name = obj?["name"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(name))
                    calls.Add((name, ParseArgs(obj?["parameters"] ?? obj?["arguments"])));
            }
            catch { /* not a tool call - treat as normal text */ }
        }
        return calls;
    }

    private static JsonObject ParseArgs(JsonNode? node) => node switch
    {
        JsonObject o => (JsonObject)o.DeepClone(),
        JsonValue v when v.TryGetValue<string>(out var s) && s.TrimStart().StartsWith('{') => JsonNode.Parse(s)?.AsObject() ?? [],
        _ => [],
    };

    private void TrimHistory()
    {
        while (_history.Count > MaxHistoryMessages)
        {
            _history.RemoveAt(0);
            // Never start the history with an orphaned tool result / assistant message.
            while (_history.Count > 0 && _history[0]["role"]?.GetValue<string>() != "user")
                _history.RemoveAt(0);
        }
    }

    private static JsonObject Message(string role, string content) => new() { ["role"] = role, ["content"] = content };

    private static string Shorten(string s, int max)
    {
        s = s.ReplaceLineEndings(" ");
        return s.Length <= max ? s : s[..max] + "…";
    }
}
