using System.Text.RegularExpressions;

namespace JarvisMobile.Voice;

/// <summary>Jarvis's voice: the phone's text-to-speech engine. Tamil replies use a Tamil voice automatically.</summary>
public sealed partial class SpeechOutput
{
    private CancellationTokenSource? _cts;
    private IEnumerable<Locale>? _locales;

    public async Task SpeakAsync(string text)
    {
        Stop();
        text = Clean(text);
        if (text.Length == 0) return;

        var cts = _cts = new CancellationTokenSource();
        _locales ??= await TextToSpeech.Default.GetLocalesAsync();

        var wantTamil = TamilScript().IsMatch(text);
        var locale = _locales.FirstOrDefault(l => wantTamil
                         ? l.Language.StartsWith("ta", StringComparison.OrdinalIgnoreCase)
                         : l.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase) && l.Country is "IN" or "GB")
                     ?? _locales.FirstOrDefault(l => l.Language.StartsWith(wantTamil ? "ta" : "en", StringComparison.OrdinalIgnoreCase));

        try
        {
            var speak = TextToSpeech.Default.SpeakAsync(text, new SpeechOptions { Locale = locale, Pitch = 0.95f, Rate = 1.05f }, cts.Token);
            // Safety net: if the phone's TTS engine never reports "done" (broken/missing engine, no audio output),
            // don't let the whole conversation hang. ~14 characters per second + 3 s margin, max 60 s.
            var limit = TimeSpan.FromSeconds(Math.Min(60, 3 + text.Length / 14.0));
            if (await Task.WhenAny(speak, Task.Delay(limit)) != speak)
            {
                Core.Net.Log($"TTS did not finish within {limit.TotalSeconds:0}s - continuing");
                cts.Cancel();
            }
        }
        catch (OperationCanceledException) { /* interrupted by the user */ }
        catch (Exception ex)
        {
            Core.Net.Log("TTS failed: " + ex.Message);   // no voice, but the reply is still on screen
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    private static string Clean(string text)
    {
        text = Regex.Replace(text, @"[*#`_>]+", "");
        text = Regex.Replace(text, @"https?://\S+", "");
        text = Regex.Replace(text, @"[\uD800-\uDFFF]", "");   // emoji
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"[஀-௿]")]
    private static partial Regex TamilScript();
}
