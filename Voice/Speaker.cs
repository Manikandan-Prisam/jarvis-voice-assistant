using System.Speech.Synthesis;
using System.Text.RegularExpressions;

namespace Jarvis.Voice;

/// <summary>Jarvis's voice (Windows text-to-speech). Thread-safe, so reminders can speak from background tasks.</summary>
public sealed partial class Speaker : IDisposable
{
    private readonly SpeechSynthesizer _synth = new();
    private readonly object _lock = new();
    private readonly bool _enabled;

    public Speaker(Config config, bool enabled)
    {
        _enabled = enabled;
        _synth.SetOutputToDefaultAudioDevice();
        var voice = _synth.GetInstalledVoices()
            .Select(v => v.VoiceInfo)
            .FirstOrDefault(v => v?.Name?.Contains(config.VoiceName, StringComparison.OrdinalIgnoreCase) == true);
        if (voice?.Name is { } name) _synth.SelectVoice(name);
        _synth.Rate = Math.Clamp(config.SpeechRate, -10, 10);
    }

    public void Say(string text)
    {
        text = Clean(text);
        if (text.Length == 0) return;
        Ui.Jarvis(text);
        if (!_enabled) return;
        lock (_lock) _synth.Speak(text);
    }

    /// <summary>Strip markdown/emoji so the voice doesn't read symbols aloud.</summary>
    private static string Clean(string text)
    {
        text = MarkdownChars().Replace(text, "");
        text = Emoji().Replace(text, "");
        return Whitespace().Replace(text, " ").Trim();
    }

    [GeneratedRegex(@"[*#`_>]+")] private static partial Regex MarkdownChars();
    [GeneratedRegex(@"[\uD800-\uDFFF]")] private static partial Regex Emoji();
    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();

    public void Dispose() => _synth.Dispose();
}
