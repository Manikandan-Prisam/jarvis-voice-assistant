using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Tools;

namespace Jarvis.Brain;

/// <summary>
/// Instant replies for common commands - no AI needed, so they run in well under a second.
/// Anything not matched here (or that fails) goes to the AI brain as usual.
/// </summary>
public sealed partial class QuickCommands(Config config, ToolRegistry tools)
{
    private static readonly HashSet<string> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop", "documents", "my documents", "downloads", "pictures", "photos", "music", "videos",
        "this pc", "my computer", "recycle bin", "trash", "home", "appdata", "temp",
    };

    /// <returns>The spoken reply, or null if this isn't a quick command.</returns>
    public async Task<string?> TryHandleAsync(string heard)
    {
        var t = Normalize(heard);
        if (t.Length == 0) return null;
        var sir = config.UserTitle;
        Match m;

        // ---- time / date ----
        if (Regex.IsMatch(t, @"^(what('s| is) the time|what time is it|time|tell me the time|current time)( now)?$"))
            return $"It's {DateTime.Now:h:mm tt}, {sir}.";
        if (Regex.IsMatch(t, @"^(what('s| is) (today's|the) date|what day is (it|today)|today's date|date)( today)?$"))
            return $"Today is {DateTime.Now:dddd, d MMMM yyyy}, {sir}.";

        // ---- volume ----
        if ((m = Regex.Match(t, @"^(?:set )?(?:the )?volume (?:to |at )?(\d{1,3})(?: percent|%)?$")).Success)
            return await Run("volume", new() { ["action"] = "set", ["percent"] = int.Parse(m.Groups[1].Value) }, heard);
        if (Regex.IsMatch(t, @"^((turn |increase |raise )?(the )?volume up|increase (the )?volume|louder|raise (the )?volume)$"))
            return await Run("volume", new() { ["action"] = "up" }, heard);
        if (Regex.IsMatch(t, @"^((turn |decrease |lower )?(the )?volume down|decrease (the )?volume|lower (the )?volume|quieter|softer)$"))
            return await Run("volume", new() { ["action"] = "down" }, heard);
        if (Regex.IsMatch(t, @"^(mute|unmute)( the)?( volume| sound| audio)?$"))
            return await Run("volume", new() { ["action"] = "mute" }, heard);

        // ---- media ----
        if (Regex.IsMatch(t, @"^(play|pause|resume|stop)( the)?( music| song| video| playback)?$"))
            return await Run("media_control", new() { ["action"] = t.StartsWith("stop") ? "stop" : "play_pause" }, heard);
        if (Regex.IsMatch(t, @"^(next|skip)( the)?( song| track| video)?$|^play (the )?next( song| track)?$"))
            return await Run("media_control", new() { ["action"] = "next" }, heard);
        if (Regex.IsMatch(t, @"^(previous|last|go back)( song| track| video)?$|^play (the )?previous( song| track)?$"))
            return await Run("media_control", new() { ["action"] = "previous" }, heard);
        if ((m = Regex.Match(t, @"^play (.+?)(?: on youtube| in youtube| from youtube)?$")).Success && m.Groups[1].Value is not ("music" or "song" or "a song"))
            return await Run("play_youtube", new() { ["query"] = m.Groups[1].Value }, heard);

        // ---- power ----
        if (Regex.IsMatch(t, @"^lock( the| my)?( pc| computer| laptop| screen| system)?$"))
            return await Run("power", new() { ["action"] = "lock" }, heard);
        if (Regex.IsMatch(t, @"^(shut ?down|turn off|switch off|power off)( the| my)? (pc|computer|laptop|system)$|^shut ?down$"))
            return await Run("power", new() { ["action"] = "shutdown" }, heard);
        if (Regex.IsMatch(t, @"^(restart|reboot)( the| my)?( pc| computer| laptop| system)?$"))
            return await Run("power", new() { ["action"] = "restart" }, heard);
        if (Regex.IsMatch(t, @"^(cancel|abort|stop)( the)? (shut ?down|restart)$"))
            return await Run("power", new() { ["action"] = "cancel_shutdown" }, heard);
        if (Regex.IsMatch(t, @"^(go to )?sleep( mode)?$|^(put )?(the |my )?(pc|computer|laptop) to sleep$"))
            return await Run("power", new() { ["action"] = "sleep" }, heard);

        // ---- screen / keys ----
        if (Regex.IsMatch(t, @"^(take|capture)( a)? (screenshot|screen ?shot|snapshot)$|^screenshot$"))
            return await Run("take_screenshot", [], heard);
        if (Regex.IsMatch(t, @"^(show|go to)( the)? desktop$|^minimi[sz]e (everything|all)( windows)?$"))
            return await Run("press_keys", new() { ["keys"] = "win+d" }, heard);
        if ((m = Regex.Match(t, @"^(?:set )?(?:the )?brightness (?:to )?(\d{1,3})(?: percent|%)?$")).Success)
            return await Run("set_brightness", new() { ["percent"] = int.Parse(m.Groups[1].Value) }, heard);

        // ---- weather / news / search ----
        if ((m = Regex.Match(t, @"^(?:what(?:'s| is) )?(?:the )?weather(?: like)?(?: today| now)?(?: in| at| for)? ?(.*?)(?: today| now)?$")).Success)
            return SpokenWeather(await Run("get_weather", new() { ["city"] = m.Groups[1].Value }, heard, raw: true));
        if ((m = Regex.Match(t, @"^(?:(?:search|google|look up)(?: google)?(?: for)?) (.+)$")).Success)
            return await Run("web_search", new() { ["query"] = m.Groups[1].Value }, heard);

        // ---- reminders ----
        if ((m = Regex.Match(t, @"^(?:remind me|set a reminder) in (\d+|an?|one) (second|minute|hour)s? (?:to |about |that )?(.+)$")).Success)
        {
            var minutes = Amount(m.Groups[1].Value) * m.Groups[2].Value switch { "second" => 1 / 60.0, "hour" => 60, _ => 1 };
            return await Run("set_reminder", new() { ["minutes"] = minutes, ["message"] = m.Groups[3].Value }, heard);
        }
        if ((m = Regex.Match(t, @"^(?:set )?(?:a )?timer (?:for )?(\d+|an?|one) (second|minute|hour)s?$")).Success)
        {
            var minutes = Amount(m.Groups[1].Value) * m.Groups[2].Value switch { "second" => 1 / 60.0, "hour" => 60, _ => 1 };
            return await Run("set_reminder", new() { ["minutes"] = minutes, ["message"] = "your timer is done" }, heard);
        }

        // ---- open / close ----
        if ((m = Regex.Match(t, @"^(?:open|launch|start|run)(?: up)? (?:the |my )?(.+?)(?: app| application| folder)?$")).Success)
        {
            var target = m.Groups[1].Value;
            if (KnownFolders.Contains(target) || Regex.IsMatch(target, @"^[a-z] drive$"))
                return await Run("open_folder", new() { ["name"] = target }, heard);
            if (Regex.IsMatch(target, @"\.(com|org|net|in|io|ai|dev|co)\b") || target is "youtube" or "gmail" or "github" or "facebook" or "instagram" or "linkedin")
                return await Run("open_website", new() { ["url"] = target.Contains('.') ? target.Replace(" ", "") : target + ".com" }, heard);
            return await Run("open_app", new() { ["name"] = target }, heard);
        }
        if ((m = Regex.Match(t, @"^(?:close|quit|exit|kill)(?: the| my)? (.+?)(?: app| application| window)?$")).Success
            && m.Groups[1].Value is not ("it" or "this" or "that" or "them" or "everything" or "all"))
            return await Run("close_app", new() { ["name"] = m.Groups[1].Value }, heard);

        return null;
    }

    /// <summary>Runs a tool. Returns null on error so the AI brain gets a chance instead.</summary>
    private async Task<string?> Run(string tool, JsonObject args, string heard, bool raw = false)
    {
        Ui.Tool($"{tool} {args.ToJsonString()}  (quick)");
        var result = await tools.ExecuteAsync(tool, args, heard);
        Ui.Tool($"→ {result.ReplaceLineEndings(" ")}");
        if (result.StartsWith("Error", StringComparison.OrdinalIgnoreCase)) return null;
        if (raw || result.StartsWith("The user said no")) return result;
        return $"{result.TrimEnd('.', ' ')}, {config.UserTitle}.";
    }

    private string? SpokenWeather(string? report) => report is null ? null :
        Regex.Replace(report, @"\+?(-?\d+)°C", "$1 degrees").Replace("km/h", " kilometres per hour")
             .Replace("↓", "").Replace("↑", "").Replace("←", "").Replace("→", "").Replace("↗", "").Replace("↘", "").Replace("↙", "").Replace("↖", "")
        + $" That's the forecast, {config.UserTitle}.";

    private static double Amount(string s) => int.TryParse(s, out var n) ? n : 1;

    /// <summary>"Jarvis, could you please Open Chrome for me?" -> "open chrome"</summary>
    public static string Normalize(string text)
    {
        var t = text.ToLowerInvariant().Replace("’", "'").Replace("﻿", "");
        t = Regex.Replace(t, @"[,!?;:""]|\.(?=\s|$)", " ");   // keep dots inside "youtube.com"
        t = Regex.Replace(t, @"\s+", " ").Trim();
        t = Regex.Replace(t, @"^((hey|ok|okay|hi) )?jarvis ", "");
        t = Regex.Replace(t, @"^(please |can you |could you |would you |will you |kindly |i want you to |i need you to |just )+", "");
        t = Regex.Replace(t, @"( please| for me| now| right now| jarvis)+$", "");
        return t.Trim();
    }
}
