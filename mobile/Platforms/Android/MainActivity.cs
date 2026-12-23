using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using JarvisMobile.Core;

namespace JarvisMobile;

// ASSIST: lets you pick Jarvis as the phone's "Digital assistant app" (long-press Home / Power opens it and starts listening).
// VOICE_COMMAND: long-press on a Bluetooth headset button.
// WAKE: sent by WakeWordService when it hears "Hey Jarvis".
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter([Intent.ActionAssist, "android.intent.action.VOICE_COMMAND"], Categories = [Intent.CategoryDefault])]
public class MainActivity : MauiAppCompatActivity
{
    public static bool IsInForeground { get; private set; }

    /// <summary>If Jarvis froze ("not responding") last time, write where the UI thread was stuck to logcat (tag JarvisAnr).</summary>
    private static void LogLastHang()
    {
        try
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;
            var am = (ActivityManager)Platform.AppContext.GetSystemService(ActivityService)!;
            var last = am.GetHistoricalProcessExitReasons(Platform.AppContext.PackageName, 0, 5)
                .FirstOrDefault(e => e.Reason == (int)ApplicationExitInfoReason.Anr);
            if (last is null || Preferences.Default.Get("last_anr_logged", 0L) == last.Timestamp) return;
            Preferences.Default.Set("last_anr_logged", last.Timestamp);
            using var stream = last.TraceInputStream;
            if (stream is null) return;
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            var main = text.IndexOf("\"main\"", StringComparison.Ordinal);
            var excerpt = main >= 0 ? text.Substring(main, Math.Min(6000, text.Length - main)) : text[..Math.Min(6000, text.Length)];
            Android.Util.Log.Warn("JarvisAnr", $"Last hang at {DateTimeOffset.FromUnixTimeMilliseconds(last.Timestamp).ToLocalTime()}: {last.Description}");
            foreach (var line in excerpt.Split('\n').Take(60)) Android.Util.Log.Warn("JarvisAnr", line);
        }
        catch (Exception ex) { Android.Util.Log.Warn("JarvisAnr", "could not read: " + ex.Message); }
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Task.Run(LogLastHang);
        HandleLaunch(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleLaunch(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        IsInForeground = true;
    }

    protected override void OnPause()
    {
        IsInForeground = false;
        base.OnPause();
    }

    protected override void OnStop()
    {
        // Only appear over the lock screen for a wake-word launch, not permanently.
        if (OperatingSystem.IsAndroidVersionAtLeast(27))
        {
            SetShowWhenLocked(false);
            SetTurnScreenOn(false);
        }
        base.OnStop();
    }

    private void HandleLaunch(Intent? intent)
    {
        switch (intent?.Action)
        {
            case WakeWordService.ActionWake:
                // Light up the screen and show over the lock screen, like a phone call.
                if (OperatingSystem.IsAndroidVersionAtLeast(27))
                {
                    SetShowWhenLocked(true);
                    SetTurnScreenOn(true);
                }
                AssistLauncher.Request();
                break;
            case Intent.ActionAssist:
            case "android.intent.action.VOICE_COMMAND":
                AssistLauncher.Request();
                break;
        }
    }
}
