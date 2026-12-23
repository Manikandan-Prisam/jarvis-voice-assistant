using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using JarvisMobile.Core;
using JarvisMobile.Voice;
using AEncoding = Android.Media.Encoding;
using ASettings = Android.Provider.Settings;

namespace JarvisMobile;

/// <summary>
/// Foreground service that keeps the microphone open and runs the offline "Hey Jarvis" detector.
/// Shows a permanent notification ("Jarvis is listening") - Android requires that for background mic use.
/// When the wake word is heard it pauses itself (so the speech recognizer can use the mic) and opens Jarvis.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMicrophone)]
public sealed class WakeWordService : Service
{
    public const string ActionStop = "com.jarvis.mobile.STOP_WAKE";
    public const string ActionWake = "com.jarvis.mobile.WAKE";

    private const string ServiceChannel = "jarvis_listening";
    private const string AlertChannel = "jarvis_wake_alert";
    private const int ServiceNotificationId = 7;
    private const int AlertNotificationId = 8;

    /// <summary>True while Jarvis is talking with the user (mic is needed elsewhere).</summary>
    public static volatile bool Paused;

    /// <summary>True while this service holds the microphone (AudioRecord open).</summary>
    public static volatile bool MicInUse;

    /// <summary>Highest wake score in the last ~2 s and mic loudness (RMS) - shown live in Settings for testing.</summary>
    public static volatile float RecentPeak;
    public static volatile float MicLevel;

    public static WakeWordService? Instance { get; private set; }

    /// <summary>Set by Settings after voice training so the listening loop reloads the user's samples.</summary>
    public static volatile bool ReloadTemplates = true;
    public static string TemplatesPath => Path.Combine(FileSystem.AppDataDirectory, "wake_voice.json");
    private WakeTemplates _personal = new();
    private readonly Queue<float> _recentScores = new();

    private volatile bool _running;
    private Thread? _thread;
    private WakeWordDetector? _detector;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            AppSettings.WakeWordEnabled = false;
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        Instance = this;
        CreateChannels();
        var notification = BuildServiceNotification("Say “Jarvis” anytime");
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(ServiceNotificationId, notification, ForegroundService.TypeMicrophone);
        else
            StartForeground(ServiceNotificationId, notification);

        if (!_running)
        {
            _running = true;
            _thread = new Thread(ListenLoop) { IsBackground = true, Name = "HeyJarvis" };
            _thread.Start();
        }
        // NotSticky: Android 14 forbids restarting a microphone service from the background anyway.
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        _running = false;
        _thread?.Join(1500);
        _detector?.Dispose();
        _detector = null;
        Instance = null;
        base.OnDestroy();
    }

    // ---------------- listening loop ----------------

    private void ListenLoop()
    {
        AudioRecord? recorder = null;
        try
        {
            _detector ??= new WakeWordDetector(Asset("melspectrogram.onnx"), Asset("embedding_model.onnx"), Asset("hey_jarvis.onnx"));
            var chunk = new short[WakeWordDetector.ChunkSamples];

            while (_running)
            {
                if (Paused)
                {
                    Release(ref recorder);
                    Thread.Sleep(150);
                    continue;
                }

                if (recorder is null)
                {
                    recorder = CreateRecorder();
                    if (recorder is null) { Thread.Sleep(2000); continue; }   // mic busy (call, camera...) - retry
                    recorder.StartRecording();
                    Android.Util.Log.Info("JarvisWake", "mic opened");
                    MicInUse = true;
                    _detector.Reset();
                    _personal.Reset();
                    _recentScores.Clear();
                }
                if (ReloadTemplates) { ReloadTemplates = false; _personal = WakeTemplates.Load(TemplatesPath); Android.Util.Log.Info("JarvisWake", $"personal voice: {_personal.Templates.Count} samples, threshold {_personal.Threshold:0.000}"); }

                int read = 0;
                while (read < chunk.Length && _running && !Paused)
                {
                    var n = recorder.Read(chunk, read, chunk.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < chunk.Length)
                {
                    if (!Paused) { Release(ref recorder); Thread.Sleep(500); }
                    continue;
                }

                var score = _detector.Process(chunk);
                _recentScores.Enqueue(score);
                if (_recentScores.Count > 12) _recentScores.Dequeue();          // ~1 s
                var distance = _personal.Push(_detector.LastEmbedding!);
                Track(score, chunk, distance);

                // Wake on a strong model score, or when the user's own trained "Jarvis" matches and the model agrees a little
                // (tested: matching alone confuses "Service"/"Nervous"; those score 0.00 on the model, "Jarvis" 0.05+).
                var personalHit = _personal.IsTrained && distance <= Math.Max(_personal.Threshold, 0.12f) && _recentScores.Max() >= 0.02f;
                if (score >= AppSettings.WakeThreshold || personalHit)
                {
                    Android.Util.Log.Info("JarvisWake", $"WAKE by {(personalHit ? "your voice" : "model")}: score {score:0.000}, voice distance {distance:0.000}");
                    Paused = true;
                    Release(ref recorder);
                    Android.Util.Log.Info("JarvisWake", $"wake score {score:0.000}");
                    _windowPeak = 0;
                    OnWakeWord();
                }
            }
        }
        catch (Exception ex)
        {
            Android.Util.Log.Error("JarvisWake", "stopped: " + ex);
            UpdateServiceNotification("Wake word stopped: " + ex.Message);
        }
        finally
        {
            Release(ref recorder);
        }
    }

    // Diagnostics: peak score per 2 s window (logged when something word-like was heard) and mic loudness every 10 s.
    private float _windowPeak;
    private double _windowRms;
    private int _windowChunks, _logCounter;

    private float _windowDistance = 1f;
    public static volatile float RecentDistance = 1f;

    private void Track(float score, short[] chunk, float distance)
    {
        _windowDistance = Math.Min(_windowDistance, distance);
        double sum = 0;
        foreach (var s in chunk) sum += s * (double)s;
        var rms = Math.Sqrt(sum / chunk.Length);
        _windowPeak = Math.Max(_windowPeak, score);
        _windowRms = Math.Max(_windowRms, rms);
        if (++_windowChunks < 25) return;                       // 25 x 80 ms = 2 s

        RecentPeak = _windowPeak;
        RecentDistance = _windowDistance;
        MicLevel = (float)_windowRms;
        if (_windowPeak >= 0.02f || _windowDistance < 0.2f || ++_logCounter % 5 == 0)
            Android.Util.Log.Info("JarvisWake", $"peak score {_windowPeak:0.000} (wakes at {AppSettings.WakeThreshold:0.00}), voice distance {_windowDistance:0.000}, mic level {_windowRms:0}");
        _windowPeak = 0; _windowRms = 0; _windowChunks = 0; _windowDistance = 1f;
    }

    private byte[] Asset(string name)
    {
        using var input = Assets!.Open("wakeword/" + name);
        using var ms = new MemoryStream();
        input.CopyTo(ms);
        return ms.ToArray();
    }

    private static AudioRecord? CreateRecorder()
    {
        if (Platform.AppContext.CheckSelfPermission(Android.Manifest.Permission.RecordAudio) != Permission.Granted) return null;
        var min = AudioRecord.GetMinBufferSize(WakeWordDetector.SampleRate, ChannelIn.Mono, AEncoding.Pcm16bit);
        var recorder = new AudioRecord(AudioSource.VoiceRecognition, WakeWordDetector.SampleRate, ChannelIn.Mono, AEncoding.Pcm16bit,
            Math.Max(min, WakeWordDetector.ChunkSamples * 2 * 4));
        if (recorder.State == State.Initialized) return recorder;
        recorder.Release();
        return null;
    }

    private static void Release(ref AudioRecord? recorder)
    {
        if (recorder is null) return;
        try { recorder.Stop(); } catch { }
        recorder.Release();
        recorder = null;
        MicInUse = false;
    }

    // ---------------- wake! ----------------

    private void OnWakeWord()
    {
        Android.Util.Log.Info("JarvisWake", "WAKE - opening Jarvis (in foreground: " + MainActivity.IsInForeground + ")");
        Vibrate();

        var open = new Intent(this, typeof(MainActivity))
            .SetAction(ActionWake)
            .AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop | ActivityFlags.ReorderToFront);

        // Android 10+ blocks background apps from opening screens unless "Display over other apps" is allowed.
        var canOpen = MainActivity.IsInForeground || !OperatingSystem.IsAndroidVersionAtLeast(29) || ASettings.CanDrawOverlays(this);
        if (canOpen)
        {
            try { StartActivity(open); }
            catch { canOpen = false; }
        }
        if (!canOpen) ShowTapToTalk(open);

        // If nobody starts a conversation (ignored notification, blocked launch), go back to listening.
        _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ =>
        {
            if (!WakeControl.InConversation) Paused = false;
        });
    }

    private void Vibrate()
    {
        try
        {
            var vibrator = OperatingSystem.IsAndroidVersionAtLeast(31)
                ? ((VibratorManager)GetSystemService(VibratorManagerService)!).DefaultVibrator
                : (Vibrator)GetSystemService(VibratorService)!;
            vibrator.Vibrate(VibrationEffect.CreateOneShot(70, VibrationEffect.DefaultAmplitude));
        }
        catch { /* no vibrator */ }
    }

    private void ShowTapToTalk(Intent open)
    {
        var pending = PendingIntent.GetActivity(this, 1, open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        var n = new Notification.Builder(this, AlertChannel)
            .SetSmallIcon(Resource.Mipmap.appicon)
            .SetContentTitle("Yes, sir?")
            .SetContentText("Tap to talk to Jarvis")
            .SetCategory(Notification.CategoryCall)
            .SetAutoCancel(true)
            .SetTimeoutAfter(20000)
            .SetContentIntent(pending)
            .SetFullScreenIntent(pending, true)
            .Build();
        ((NotificationManager)GetSystemService(NotificationService)!).Notify(AlertNotificationId, n);
    }

    // ---------------- notifications ----------------

    private void CreateChannels()
    {
        var manager = (NotificationManager)GetSystemService(NotificationService)!;
        manager.CreateNotificationChannel(new NotificationChannel(ServiceChannel, "Jarvis wake word listening", NotificationImportance.Low)
        {
            Description = "Shown while Jarvis listens for its wake word",
        });
        manager.CreateNotificationChannel(new NotificationChannel(AlertChannel, "Jarvis wake-up", NotificationImportance.High)
        {
            Description = "Pops up when Jarvis hears you",
        });
    }

    private Notification BuildServiceNotification(string text)
    {
        var openApp = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)), PendingIntentFlags.Immutable);
        var stop = PendingIntent.GetService(this, 2, new Intent(this, typeof(WakeWordService)).SetAction(ActionStop), PendingIntentFlags.Immutable);
#pragma warning disable CA1422, CS0618 // simple int-icon action builder is fine on all versions
        var stopAction = new Notification.Action.Builder(Android.Resource.Drawable.IcMenuCloseClearCancel, "Stop", stop).Build();
#pragma warning restore CA1422, CS0618
        return new Notification.Builder(this, ServiceChannel)
            .SetSmallIcon(Resource.Mipmap.appicon)
            .SetContentTitle("Jarvis is listening")
            .SetContentText(text)
            .SetOngoing(true)
            .SetContentIntent(openApp)
            .AddAction(stopAction)
            .Build();
    }

    private void UpdateServiceNotification(string text) =>
        ((NotificationManager)GetSystemService(NotificationService)!).Notify(ServiceNotificationId, BuildServiceNotification(text));
}

