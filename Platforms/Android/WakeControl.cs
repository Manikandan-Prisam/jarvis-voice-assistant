using Android.Content;
using JarvisMobile.Core;

namespace JarvisMobile;

/// <summary>Start / stop / pause the "Hey Jarvis" background service from the UI.</summary>
public static class WakeControl
{
    /// <summary>Set by the main page while a conversation is using the microphone.</summary>
    public static volatile bool InConversation;

    public static bool IsRunning => WakeWordService.Instance is not null;

    /// <summary>Must be called while the app is on screen (Android 14 rule for microphone services).</summary>
    public static void Start()
    {
        if (!AppSettings.WakeWordEnabled || IsRunning) return;
        var ctx = Platform.AppContext;
        WakeWordService.Paused = InConversation;
        ctx.StartForegroundService(new Intent(ctx, typeof(WakeWordService)));
    }

    public static void Stop()
    {
        var ctx = Platform.AppContext;
        ctx.StopService(new Intent(ctx, typeof(WakeWordService)));
    }

    /// <summary>Free the microphone for the speech recognizer. Waits a moment for the recorder to release.</summary>
    public static async Task PauseAsync()
    {
        InConversation = true;
        WakeWordService.Paused = true;
        // Wait (max 1.5 s) until the service has really closed its AudioRecord,
        // otherwise the speech recognizer may only get silence.
        for (int i = 0; i < 30 && WakeWordService.MicInUse; i++) await Task.Delay(50);
        await Task.Delay(150);
    }

    /// <summary>Conversation over - listen for "Hey Jarvis" again.</summary>
    public static void Resume()
    {
        InConversation = false;
        WakeWordService.Paused = false;
        if (!IsRunning && MainActivity.IsInForeground) Start();
    }
}
