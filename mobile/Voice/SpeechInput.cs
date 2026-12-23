using System.Text.RegularExpressions;
using Android.Content;
using Android.OS;
using Android.Speech;
using JarvisMobile.Core;

namespace JarvisMobile.Voice;

/// <summary>
/// Turns the user's voice into text with two engines:
///  1. The phone's speech recognizer - Google's engine is picked explicitly when installed (Xiaomi phones often
///     default to their own engine, which returns nothing or the wrong language).
///  2. Jarvis's own ears (<see cref="GeminiEars"/>): records the mic itself and lets Gemini transcribe.
/// In Auto mode, if the phone engine fails (missing, broken, no result, wrong language), Jarvis switches to
/// its own ears and remembers that for next time.
/// </summary>
public sealed partial class SpeechInput : Java.Lang.Object, IRecognitionListener
{
    private SpeechRecognizer? _recognizer;
    private TaskCompletionSource<string?>? _tcs;
    private string _lastPartial = "";
    private bool _hardFailure;
    private CancellationTokenSource? _geminiCts;
    private readonly GeminiEars _gemini = new();

    /// <summary>Live partial text while the user is speaking.</summary>
    public event Action<string>? Partial;

    /// <summary>Mic loudness 0..1, for the button animation.</summary>
    public event Action<float>? Level;

    /// <summary>Recording finished, now converting speech to text.</summary>
    public event Action? Understanding;

    /// <summary>Why the last ListenAsync returned null (shown to the user).</summary>
    public string LastProblem { get; private set; } = "";

    public SpeechInput() => _gemini.Level += l => Level?.Invoke(l);

    public static bool IsAvailable => SpeechRecognizer.IsRecognitionAvailable(Platform.AppContext);

    // Phone speech engines, tried in this order. Some phones (e.g. Xiaomi with microG, no Google app) have
    // engines that start fine but never understand anything - so an engine that fails is skipped for the session.
    private enum Engine { OnDevice, Google, Ai, Default }
    // Remembered across app restarts (reset when the user picks a voice engine in Settings).
    private static readonly List<Engine> BrokenEngines = AppSettings.BrokenSpeechEngines
        .Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(s => Enum.TryParse<Engine>(s, out var e) ? e : (Engine?)null).OfType<Engine>().ToList();

    /// <summary>Settings changed: give every phone engine a fresh chance.</summary>
    public static void ResetEngines() { BrokenEngines.Clear(); _preferred = null; }

    private static void MarkBroken(Engine e)
    {
        if (!BrokenEngines.Contains(e)) BrokenEngines.Add(e);
        AppSettings.BrokenSpeechEngines = string.Join(',', BrokenEngines);
    }
    private static Engine? _preferred;
    private Engine _current;
    private int _errorCode;
    private float _maxRms = -100;

    private static List<Engine> PhoneEngines()
    {
        var list = new List<Engine>();
        if (OperatingSystem.IsAndroidVersionAtLeast(31) && SpeechRecognizer.IsOnDeviceRecognitionAvailable(Platform.AppContext))
            list.Add(Engine.OnDevice);
        if (FindRecognizer("com.google.android.googlequicksearchbox") is not null || FindRecognizer("com.google.android.tts") is not null)
            list.Add(Engine.Google);
        if (FindRecognizer("com.google.android.as") is not null) list.Add(Engine.Ai);
        list.Add(Engine.Default);
        list.RemoveAll(BrokenEngines.Contains);
        if (_preferred is { } p && list.Remove(p)) list.Insert(0, p);
        return list;
    }

    /// <returns>The recognized text, or null if nothing was heard (see <see cref="LastProblem"/>).</returns>
    public async Task<string?> ListenAsync(string language)
    {
        if (AppSettings.VoiceEngine == 2) return await ListenWithGeminiAsync(language);

        var engines = PhoneEngines();
        foreach (var engine in engines)
        {
            var text = await ListenWithPhoneAsync(language, engine);
            if (text is not null && WrongScript(text, language))
            {
                Net.Log($"{engine} returned another language: {text}");
                MarkBroken(engine);
                LastProblem = "my speech engine heard another language - please say it once more";
                return null;
            }
            if (text is not null) { _preferred = engine; return text; }
            if (LastProblem is "stopped" or "I didn't hear anything") return null;

            if (_hardFailure)
            {
                // Broke before you even spoke: mark it and immediately listen again with the next engine.
                Net.Log($"{engine} failed (error {_errorCode}) - trying the next engine");
                MarkBroken(engine);
                continue;
            }

            // "No match" with no partial words at all: this engine hears sound but understands nothing on this phone.
            // Skip it from now on; the next attempt uses the next engine (and Gemini after the last one).
            Net.Log($"{engine}: no match (loudest sound {_maxRms:0.0} dB) - next attempt uses another engine");
            MarkBroken(engine);
            if (_preferred == engine) _preferred = null;
            return null;
        }

        if (AppSettings.VoiceEngine == 1) { LastProblem = "the phone's speech engine isn't working"; return null; }
        Net.Log("No working phone speech engine - using Gemini ears");
        return await ListenWithGeminiAsync(language);
    }

    public void Stop()
    {
        _geminiCts?.Cancel();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try { _recognizer?.StopListening(); } catch { }
            Finish(null, "stopped");
        });
    }

    // ---------------- engine 2: Jarvis's own ears (Gemini) ----------------

    private async Task<string?> ListenWithGeminiAsync(string language)
    {
        LastProblem = "";
        _geminiCts?.Cancel();
        var cts = _geminiCts = new CancellationTokenSource();
        try
        {
            var (wav, problem) = await _gemini.RecordAsync(cts.Token);
            if (wav is null) { LastProblem = problem; return null; }

            Understanding?.Invoke();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(75));
            var text = await GeminiEars.TranscribeAsync(wav, language, timeout.Token);
            if (text is null) LastProblem = "I couldn't make out the words";
            return text;
        }
        catch (System.OperationCanceledException) when (cts.IsCancellationRequested)
        {
            LastProblem = "stopped";
            return null;
        }
        catch (Exception ex) when (Net.IsNetworkError(ex) || ex is System.OperationCanceledException)
        {
            LastProblem = "I couldn't reach Google to understand your voice - check the internet";
            return null;
        }
        catch (Exception ex)
        {
            LastProblem = ex.Message.TrimEnd('.');
            return null;
        }
    }

    // ---------------- engine 1: the phone's speech recognizer ----------------

    private Task<string?> ListenWithPhoneAsync(string language, Engine engine)
    {
        _tcs?.TrySetResult(null);
        var tcs = _tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _lastPartial = "";
        _hardFailure = false;
        _errorCode = 0;
        _maxRms = -100;
        _current = engine;
        LastProblem = "";

        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                DestroyRecognizer();   // fresh recognizer every time - reusing one breaks on some phones
                var ctx = Platform.CurrentActivity ?? Platform.AppContext;
                _recognizer = CreateRecognizer(ctx, engine);
                Net.Log($"Listening with {engine} ({language})");
                _recognizer.SetRecognitionListener(this);

                _recognizer.StartListening(RecognizeIntent(language));
            }
            catch (Exception ex)
            {
                Net.Log("SpeechRecognizer start failed: " + ex.Message);
                _hardFailure = true;
                Finish(null, "the phone's speech engine wouldn't start");
            }
        });
        return tcs.Task;
    }

    private static SpeechRecognizer CreateRecognizer(Context ctx, Engine engine)
    {
        if (engine == Engine.OnDevice && OperatingSystem.IsAndroidVersionAtLeast(31))
            return SpeechRecognizer.CreateOnDeviceSpeechRecognizer(ctx)!;
        var component = engine switch
        {
            Engine.Google => FindRecognizer("com.google.android.googlequicksearchbox") ?? FindRecognizer("com.google.android.tts"),
            Engine.Ai => FindRecognizer("com.google.android.as"),
            _ => null,
        };
        return (component is null ? SpeechRecognizer.CreateSpeechRecognizer(ctx) : SpeechRecognizer.CreateSpeechRecognizer(ctx, component))!;
    }

    private static Intent RecognizeIntent(string language)
    {
        var intent = new Intent(RecognizerIntent.ActionRecognizeSpeech);
        intent.PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm);
        intent.PutExtra(RecognizerIntent.ExtraLanguage, language);
        intent.PutExtra(RecognizerIntent.ExtraLanguagePreference, language);
        intent.PutExtra(RecognizerIntent.ExtraOnlyReturnLanguagePreference, true);
        intent.PutExtra(RecognizerIntent.ExtraPartialResults, true);
        intent.PutExtra(RecognizerIntent.ExtraMaxResults, 3);
        intent.PutExtra(RecognizerIntent.ExtraCallingPackage, Platform.AppContext.PackageName);
        return intent;
    }

    private static List<Android.Content.PM.ServiceInfo>? _services;

    /// <summary>A recognition service from the given app, if installed.</summary>
    private static ComponentName? FindRecognizer(string package)
    {
        try
        {
            _services ??= Platform.AppContext.PackageManager!
                .QueryIntentServices(new Intent(RecognitionService.ServiceInterface), 0)
                .Select(r => r.ServiceInfo!)
                .Where(s => s is not null)
                .ToList();
            var s = _services.FirstOrDefault(x => x.PackageName == package);
            return s is null ? null : new ComponentName(s.PackageName!, s.Name!);
        }
        catch (Exception ex)
        {
            Net.Log("Speech engine lookup failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>Android 13+: the on-device engine lacks this language - ask Android to download it (shows a notification).</summary>
    private static void DownloadOnDeviceLanguage(string language)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        try
        {
            using var r = SpeechRecognizer.CreateOnDeviceSpeechRecognizer(Platform.AppContext)!;
            r.TriggerModelDownload(RecognizeIntent(language));
            Net.Log("Asked Android to download the on-device speech pack for " + language);
        }
        catch (Exception ex) { Net.Log("Speech pack download failed: " + ex.Message); }
    }

    /// <summary>English selected but the engine wrote Devanagari/Tamil/Arabic/... script = wrong language.</summary>
    private static bool WrongScript(string text, string language) =>
        language.StartsWith("en", StringComparison.Ordinal) && NonLatinLetters().Count(text) > text.Count(char.IsLetter) / 3;

    [GeneratedRegex(@"[Ͱ-῿　-￯]")]
    private static partial Regex NonLatinLetters();

    private void Finish(string? text, string problem)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            text = string.IsNullOrWhiteSpace(_lastPartial) ? null : _lastPartial;   // fall back to what we already heard
            if (text is null) LastProblem = problem;
        }
        _tcs?.TrySetResult(text);
        MainThread.BeginInvokeOnMainThread(DestroyRecognizer);
    }

    private void DestroyRecognizer()
    {
        if (_recognizer is null) return;
        try { _recognizer.Destroy(); } catch { }
        _recognizer = null;
    }

    // ---- IRecognitionListener ----

    public void OnResults(Bundle? results)
    {
        var text = results?.GetStringArrayList(SpeechRecognizer.ResultsRecognition)?.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        Finish(text, "I heard you but couldn't make out the words");
    }

    public void OnPartialResults(Bundle? partialResults)
    {
        var text = partialResults?.GetStringArrayList(SpeechRecognizer.ResultsRecognition)?.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (string.IsNullOrWhiteSpace(text)) return;
        _lastPartial = text;
        Partial?.Invoke(text);
    }

    public void OnError(SpeechRecognizerError error)
    {
        Net.Log($"SpeechRecognizer error ({_current}): {error}");
        _errorCode = (int)error;
        // 12 = language not supported, 13 = language pack not downloaded yet (Android 13+).
        if (_current == Engine.OnDevice && _errorCode is 12 or 13)
            DownloadOnDeviceLanguage(AppSettings.Language);
        switch (error)
        {
            case SpeechRecognizerError.NoMatch:
                Finish(null, "I couldn't understand that");
                break;
            case SpeechRecognizerError.SpeechTimeout:
                Finish(null, "I didn't hear anything");
                break;
            default:
                // Client, busy, permissions, network, server, audio, language not supported...: the engine itself is the problem.
                _hardFailure = true;
                Finish(null, $"the phone's speech engine failed ({error})");
                break;
        }
    }

    public void OnRmsChanged(float rmsdB)
    {
        _maxRms = Math.Max(_maxRms, rmsdB);
        Level?.Invoke(Math.Clamp((rmsdB + 2) / 12f, 0f, 1f));
    }

    public void OnBeginningOfSpeech() { }
    public void OnBufferReceived(byte[]? buffer) { }
    public void OnEndOfSpeech() { }
    public void OnEvent(int eventType, Bundle? @params) { }
    public void OnReadyForSpeech(Bundle? @params) { }
}
