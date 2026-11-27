using System.Globalization;
using System.Speech.Recognition;
using System.Text.RegularExpressions;

namespace Jarvis.Voice;

/// <summary>How Jarvis talks with the user (voice or keyboard).</summary>
public interface IUserChannel
{
    /// <summary>Waits for the next request. Returns null when the session should end, "" when nothing was heard.</summary>
    Task<string?> ListenAsync(CancellationToken ct);
    void Say(string text);
    Task<bool> ConfirmAsync(string question);
}

/// <summary>Keyboard in, voice + text out. Start with: Jarvis.exe --text</summary>
public sealed class TextChannel(Speaker speaker) : IUserChannel
{
    public Task<string?> ListenAsync(CancellationToken ct)
    {
        Ui.Prompt();
        return Task.FromResult(Console.ReadLine());
    }

    public void Say(string text) => speaker.Say(text);

    public Task<bool> ConfirmAsync(string question)
    {
        speaker.Say(question);
        Console.Write("  Confirm? [y/N] › ");
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        return Task.FromResult(answer is "y" or "yes");
    }
}

/// <summary>
/// Full voice mode: waits for the wake word "Jarvis", records your request, transcribes it with Whisper.
/// After Jarvis answers it keeps listening for a few seconds so you can follow up without the wake word.
/// </summary>
public sealed partial class VoiceChannel : IUserChannel, IDisposable
{
    private static readonly string[] Acknowledgements = ["Yes, {0}?", "At your service, {0}.", "I'm listening, {0}.", "Go ahead, {0}."];

    private readonly Config _config;
    private readonly Speaker _speaker;
    private readonly Transcriber _transcriber;
    private readonly SpeechRecorder _recorder;
    private readonly SpeechRecognitionEngine _wakeEngine;
    private bool _followUp;

    public VoiceChannel(Config config, Speaker speaker, Transcriber transcriber)
    {
        _config = config;
        _speaker = speaker;
        _transcriber = transcriber;
        _recorder = new SpeechRecorder(config);

        var culture = new CultureInfo("en-US");
        _wakeEngine = new SpeechRecognitionEngine(culture);
        var phrases = new Choices("jarvis", "hey jarvis", "ok jarvis", "okay jarvis", "hi jarvis", "hello jarvis");
        _wakeEngine.LoadGrammar(new Grammar(new GrammarBuilder(phrases) { Culture = culture }) { Name = "wake" });
        _wakeEngine.SetInputToDefaultAudioDevice();
    }

    public async Task<string?> ListenAsync(CancellationToken ct)
    {
        // 1) Conversation mode: right after an answer, listen briefly without needing the wake word.
        if (_followUp)
        {
            _followUp = false;
            Ui.Status($"Listening for a follow-up ({_config.FollowUpSeconds}s)...");
            var followUp = await HearAsync(TimeSpan.FromSeconds(_config.FollowUpSeconds), ct);
            if (!string.IsNullOrWhiteSpace(followUp)) return followUp;
        }

        // 2) Wait for "Jarvis".
        Ui.Status("Standing by. Say \"Jarvis\" to wake me (Ctrl+C to quit).");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var result = await Task.Run(() => _wakeEngine.Recognize(TimeSpan.FromSeconds(5)), ct);
            if (result is not null && result.Confidence >= _config.WakeWordConfidence) break;
        }

        // 3) Acknowledge and record the request.
        _speaker.Say(string.Format(Acknowledgements[Random.Shared.Next(Acknowledgements.Length)], _config.UserTitle));
        var text = await HearAsync(TimeSpan.FromSeconds(7), ct);
        if (string.IsNullOrWhiteSpace(text))
        {
            _speaker.Say($"I didn't catch that, {_config.UserTitle}.");
            return "";
        }
        return text;
    }

    public void Say(string text)
    {
        _speaker.Say(text);
        _followUp = true;
    }

    public async Task<bool> ConfirmAsync(string question)
    {
        _speaker.Say(question + " Yes or no?");
        var answer = (await HearAsync(TimeSpan.FromSeconds(6), CancellationToken.None))?.ToLowerInvariant() ?? "";
        var yes = Yes().IsMatch(answer) && !No().IsMatch(answer);
        Ui.Info(yes ? "(confirmed)" : "(not confirmed)");
        return yes;
    }

    private async Task<string?> HearAsync(TimeSpan waitForSpeech, CancellationToken ct)
    {
        Ui.Status("Listening...");
        var audio = await _recorder.RecordAsync(waitForSpeech, ct);
        if (audio is null) return null;

        Ui.Status("Transcribing...");
        var text = await _transcriber.TranscribeAsync(audio, ct);
        if (text.Length > 0) Ui.You(text);
        return text;
    }

    [GeneratedRegex(@"\b(yes|yeah|yep|yup|sure|ok|okay|go ahead|do it|confirm|confirmed|proceed|affirmative|of course)\b")]
    private static partial Regex Yes();

    [GeneratedRegex(@"\b(no|nope|don't|do not|cancel|stop|abort|wait)\b")]
    private static partial Regex No();

    public void Dispose() => _wakeEngine.Dispose();
}
