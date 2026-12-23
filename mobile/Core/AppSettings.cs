namespace JarvisMobile.Core;

/// <summary>User settings. The API key is kept in Android's encrypted SecureStorage; the rest in Preferences.</summary>
public static class AppSettings
{
    private const string KeyName = "gemini_api_key";

    public static async Task<string?> GetApiKeyAsync()
    {
#if DEBUG
        // Emulator testing only (never in the release APK): key pushed with `adb shell run-as ... files/test_key.txt`.
        var testKey = Path.Combine(FileSystem.AppDataDirectory, "test_key.txt");
        if (File.Exists(testKey)) return (await File.ReadAllTextAsync(testKey)).Trim();
#endif
        return await SecureStorage.Default.GetAsync(KeyName);
    }

    public static Task SetApiKeyAsync(string key) => SecureStorage.Default.SetAsync(KeyName, key.Trim());

    /// <summary>
    /// Preferred Gemini model. Default Flash-Lite (fast, big free quota). Older installs saved "gemini-flash-latest"
    /// (only 20 free requests/day and slow "thinking") - that value is upgraded automatically.
    /// Jarvis switches to other models by itself when one is out of quota or busy.
    /// </summary>
    public static string Model
    {
        get
        {
            var m = Preferences.Default.Get("model", Brain.GeminiClient.DefaultModel);
            return string.IsNullOrWhiteSpace(m) || m == "gemini-flash-latest" ? Brain.GeminiClient.DefaultModel : m;
        }
        set => Preferences.Default.Set("model", value.Trim());
    }

    public static string UserName
    {
        get => Preferences.Default.Get("user_name", "");
        set => Preferences.Default.Set("user_name", value.Trim());
    }

    public static string UserTitle
    {
        get => Preferences.Default.Get("user_title", "sir");
        set => Preferences.Default.Set("user_title", string.IsNullOrWhiteSpace(value) ? "sir" : value.Trim());
    }

    /// <summary>Speech recognition language: en-IN, ta-IN, en-US...</summary>
    public static string Language
    {
        get => Preferences.Default.Get("language", "en-IN");
        set => Preferences.Default.Set("language", value);
    }

    /// <summary>0 = Auto (phone engine, switch to Jarvis's own ears if it fails), 1 = phone engine only, 2 = Jarvis's own ears (Gemini).</summary>
    public static int VoiceEngine
    {
        get => Preferences.Default.Get("voice_engine", 0);
        set
        {
            Preferences.Default.Set("voice_engine", Math.Clamp(value, 0, 2));
            PhoneEngineFailed = false;   // choosing again = give the phone engines a fresh chance
            BrokenSpeechEngines = "";
            Voice.SpeechInput.ResetEngines();
        }
    }

    /// <summary>Phone speech engines that didn't work on this phone (comma list), skipped by Auto mode.</summary>
    public static string BrokenSpeechEngines
    {
        get => Preferences.Default.Get("broken_stt_engines", "");
        set => Preferences.Default.Set("broken_stt_engines", value);
    }

    /// <summary>Auto mode found the phone's speech engine unusable - use Jarvis's own ears.</summary>
    public static bool PhoneEngineFailed
    {
        get => Preferences.Default.Get("phone_stt_failed", false);
        set => Preferences.Default.Set("phone_stt_failed", value);
    }

    /// <summary>After Jarvis answers, start listening again automatically (conversation mode).</summary>
    public static bool AutoListen
    {
        get => Preferences.Default.Get("auto_listen", true);
        set => Preferences.Default.Set("auto_listen", value);
    }

    /// <summary>Background "Hey Jarvis" listening.</summary>
    public static bool WakeWordEnabled
    {
        get => Preferences.Default.Get("wake_enabled", false);
        set => Preferences.Default.Set("wake_enabled", value);
    }

    /// <summary>0 = Low (fewer false wake-ups), 1 = Medium, 2 = High (wakes more easily).</summary>
    public static int WakeSensitivity
    {
        get => Preferences.Default.Get("wake_sensitivity", 1);
        set => Preferences.Default.Set("wake_sensitivity", Math.Clamp(value, 0, 2));
    }

    /// <summary>Score the detector must reach. Measured on a real phone (Redmi Note 11 Pro, 2026-12-07): the user saying just "Jarvis" scored 0.36-0.91; unrelated speech/noise stays below 0.06.</summary>
    public static float WakeThreshold => WakeSensitivity switch { 0 => 0.45f, 2 => 0.1f, _ => 0.2f };

    /// <summary>Added to 10-digit numbers for WhatsApp (91 = India).</summary>
    public static string CountryCode
    {
        get => Preferences.Default.Get("country_code", "91");
        set => Preferences.Default.Set("country_code", value.Trim().TrimStart('+'));
    }
}
