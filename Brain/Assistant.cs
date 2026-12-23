using System.Text;
using System.Text.Json.Nodes;
using JarvisMobile.Core;
using JarvisMobile.Tools;

namespace JarvisMobile.Brain;

/// <summary>
/// The brain loop: send the conversation to Gemini, run any functions it asks for,
/// send the results back, repeat until it gives a final answer.
/// </summary>
public sealed class Assistant(GeminiClient gemini, ToolRegistry tools, MemoryStore memory)
{
    private const int MaxRounds = 6;
    private const int MaxHistory = 30;

    // Gemini "contents": user / model turns. Model turns are stored exactly as returned
    // (they can carry thought signatures that must be sent back unchanged).
    private readonly List<JsonObject> _history = [];

    /// <summary>Raised for each function Jarvis runs, so the UI can show it.</summary>
    public event Action<string>? ToolUsed;

    public void Reset() => _history.Clear();

    public async Task<string> AskAsync(string userText, CancellationToken ct)
    {
        var apiKey = await AppSettings.GetApiKeyAsync();
        if (string.IsNullOrWhiteSpace(apiKey))
            return "I need a Gemini API key before I can think, " + AppSettings.UserTitle + ". Please add it in Settings.";

        _history.Add(UserText(userText));

        for (int round = 0; round < MaxRounds; round++)
        {
            var content = await gemini.GenerateAsync(apiKey, SystemPrompt(), BuildContents(), tools.Declarations, ct);
            _history.Add(content);

            var parts = content["parts"] as JsonArray ?? [];
            var calls = parts.Select(p => p?["functionCall"]).OfType<JsonObject>().ToList();

            if (calls.Count == 0)
            {
                var answer = new StringBuilder();
                foreach (var p in parts)
                    if (p?["thought"]?.GetValue<bool>() != true && p?["text"] is JsonNode t) answer.Append(t.GetValue<string>());
                Trim();
                var text = answer.ToString().Trim();
                return text.Length > 0 ? text : $"Done, {AppSettings.UserTitle}.";
            }

            var responses = new JsonArray();
            foreach (var call in calls)
            {
                var name = call["name"]?.GetValue<string>() ?? "";
                var args = call["args"] as JsonObject ?? [];
                ToolUsed?.Invoke($"⚙ {name} {args.ToJsonString()}");

                var result = await tools.ExecuteAsync(name, args);
                ToolUsed?.Invoke($"   → {Shorten(result)}");

                var response = new JsonObject { ["name"] = name, ["response"] = new JsonObject { ["result"] = result } };
                if (call["id"] is JsonNode id) response["id"] = id.DeepClone();
                responses.Add(new JsonObject { ["functionResponse"] = response });
            }
            _history.Add(new JsonObject { ["role"] = "user", ["parts"] = responses });
        }

        Trim();
        return $"That took more steps than I'd like, {AppSettings.UserTitle}. Could you rephrase it?";
    }

    /// <summary>English by default; never drift into Hindi/other languages just because a word looked foreign.</summary>
    private static string LanguageRule() => AppSettings.Language switch
    {
        "ta-IN" => "reply in Tamil (Tamil script). If the user writes in English, reply in English.",
        "hi-IN" => "reply in Hindi. If the user writes in English, reply in English.",
        _ => "ALWAYS reply in English. Only if the user clearly speaks Tamil or Tanglish (Tamil in English letters), reply in Tanglish written in English letters. Never reply in Hindi or any other language unless the user explicitly asks for it.",
    };

    private string SystemPrompt()
    {
        var who = string.IsNullOrWhiteSpace(AppSettings.UserName) ? "the user" : AppSettings.UserName;
        var title = AppSettings.UserTitle;
        var sb = new StringBuilder($"""
            You are J.A.R.V.I.S., the personal AI assistant of {who}, living on their Android phone - like Tony Stark's JARVIS.
            Personality: calm, confident, loyal, helpful, with light dry wit. Address the user as "{title}".

            Rules:
            - Your replies are SPOKEN ALOUD. Keep them short and natural: usually 1-3 sentences. Plain text only, no markdown, lists, emojis or URLs.
            - Language: {LanguageRule()}
            - When the user asks you to DO something on the phone (call, message, alarm, timer, flashlight, volume, open an app, navigate, play music...) call the right function.
            - For live information (weather, news, facts about recent events) call the right function. For general knowledge, maths, advice, writing, translation and chat, answer directly.
            - If a contact name is ambiguous, ask which one. Never invent phone numbers or function results.
            - If a function fails, briefly explain why and suggest what the user can do.
            - Things the phone cannot do from an app (toggle Wi-Fi/Bluetooth/mobile data, brightness, airplane mode): open the matching settings screen with open_settings and say so.
            - If the user shares something personal worth keeping (birthday, preferences, family names), call remember.

            Current date and time: {DateTime.Now:dddd, d MMMM yyyy, h:mm tt}.
            Phone: {DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}, Android {DeviceInfo.Current.VersionString}.

            """);

        if (memory.Facts.Count > 0)
        {
            sb.AppendLine("Things you remember about the user:");
            foreach (var f in memory.Facts) sb.AppendLine("- " + f);
        }
        return sb.ToString();
    }

    private JsonArray BuildContents()
    {
        var arr = new JsonArray();
        foreach (var m in _history) arr.Add(m.DeepClone());
        return arr;
    }

    /// <summary>Keeps the history short; it must always start with a plain user text turn.</summary>
    private void Trim()
    {
        while (_history.Count > MaxHistory)
        {
            _history.RemoveAt(0);
            while (_history.Count > 0 && !IsUserText(_history[0])) _history.RemoveAt(0);
        }

        static bool IsUserText(JsonObject m) =>
            m["role"]?.GetValue<string>() == "user" && m["parts"]?[0]?["text"] is not null;
    }

    private static JsonObject UserText(string text) =>
        new() { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) };

    private static string Shorten(string s)
    {
        s = s.ReplaceLineEndings(" ");
        return s.Length <= 160 ? s : s[..160] + "…";
    }
}
