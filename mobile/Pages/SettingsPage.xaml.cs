using JarvisMobile.Brain;
using JarvisMobile.Core;
using JarvisMobile.Tools;

namespace JarvisMobile;

public partial class SettingsPage : ContentPage
{
    private static readonly (string Code, string Name)[] Languages =
    [
        ("en-IN", "English (India)"),
        ("ta-IN", "தமிழ் Tamil"),
        ("en-US", "English (US)"),
        ("en-GB", "English (UK)"),
        ("hi-IN", "हिन्दी Hindi"),
    ];

    private readonly bool _firstRun;
    private bool _loading;

    public SettingsPage(bool firstRun)
    {
        InitializeComponent();
        _firstRun = firstRun;
        WelcomeLabel.IsVisible = firstRun;
        LanguagePicker.ItemsSource = Languages.Select(l => l.Name).ToList();
        VoiceEnginePicker.ItemsSource = new List<string>
        {
            "Auto (recommended)",
            "Phone's speech engine (Google)",
            "Jarvis's own ears (Gemini)",
        };
        SensitivityPicker.ItemsSource = new List<string>
        {
            "Low – fewer accidental wake-ups",
            "Medium – recommended",
            "High – wakes more easily (noisy places)",
        };
    }

    private IDispatcherTimer? _meter;
    private float _bestScore;

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _meter?.Stop();
    }

    /// <summary>Live wake-word test: shows how strongly the detector recognised the last thing you said.</summary>
    private void UpdateMeter()
    {
        if (!AppSettings.WakeWordEnabled || !WakeControl.IsRunning) { WakeMeterLabel.Text = ""; return; }
        var peak = WakeWordService.RecentPeak;
        _bestScore = Math.Max(_bestScore, peak);
        var mic = WakeWordService.MicLevel;
        WakeMeterLabel.Text =
            "Live test - say “Jarvis” now:\n" +
            $"score {peak:0.00}  (best {_bestScore:0.00}, wakes at {AppSettings.WakeThreshold:0.00})\n" +
            (File.Exists(WakeWordService.TemplatesPath) ? $"your-voice match {WakeWordService.RecentDistance:0.00} (lower = closer)\n" : "") +
            (mic < 30 ? "⚠ Mic is silent - another app or the phone is blocking it" : $"mic level {mic:0} ✓");
    }

    // ---------------- voice training (personal wake word) ----------------

    private bool _training;

    private async void OnTrainClicked(object? sender, EventArgs e)
    {
        if (_training) return;
        if (!await Droid.Ensure<Permissions.Microphone>())
        {
            await DisplayAlertAsync("Jarvis", "Voice training needs microphone permission.", "OK");
            return;
        }

        _training = true;
        TrainButton.IsEnabled = false;
        await WakeControl.PauseAsync();   // free the microphone
        try
        {
            TrainLabel.Text = "Getting ready…";
            var models = await Task.WhenAll(Asset("melspectrogram.onnx"), Asset("embedding_model.onnx"), Asset("hey_jarvis.onnx"));
            using var detector = await Task.Run(() => new Voice.WakeWordDetector(models[0], models[1], models[2]));

            var voice = new Voice.WakeTemplates();
            for (int attempt = 0; voice.Templates.Count < 3 && attempt < 7; attempt++)
            {
                TrainLabel.Text = $"🎙 Say “Jarvis” now  ({voice.Templates.Count + 1} of 3)";
                try { Vibration.Default.Vibrate(TimeSpan.FromMilliseconds(60)); } catch { }
                var pcm = await Task.Run(() => RecordSeconds(2.4));
                var sample = pcm is null ? null : await Task.Run(() => Voice.WakeTemplates.Extract(detector, pcm));
                if (sample is null)
                {
                    TrainLabel.Text = pcm is null ? "Couldn't open the microphone - close other apps using it." : "Didn't catch that - say just “Jarvis”, once, clearly.";
                    await Task.Delay(1500);
                    continue;
                }
                voice.Templates.Add(sample);
                TrainLabel.Text = "✓ Got it";
                await Task.Delay(700);
            }

            if (voice.Templates.Count < 3)
            {
                TrainLabel.Text = "Training didn't finish - try again somewhere quieter.";
                return;
            }
            voice.Calibrate();
            voice.Save(WakeWordService.TemplatesPath);
            WakeWordService.ReloadTemplates = true;
            _bestScore = 0;
            TrainLabel.Text = "✓ Trained with your voice! Say “Jarvis” to test - Jarvis should open.";
        }
        catch (Exception ex)
        {
            TrainLabel.Text = "Training failed: " + ex.Message;
        }
        finally
        {
            _training = false;
            TrainButton.IsEnabled = true;
            WakeControl.Resume();
        }
    }

    private static async Task<byte[]> Asset(string name)
    {
        await using var s = await FileSystem.OpenAppPackageFileAsync("wakeword/" + name);
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    private static short[]? RecordSeconds(double seconds)
    {
        const int rate = 16000;
        var total = (int)(rate * seconds);
        var min = Android.Media.AudioRecord.GetMinBufferSize(rate, Android.Media.ChannelIn.Mono, Android.Media.Encoding.Pcm16bit);
        using var rec = new Android.Media.AudioRecord(Android.Media.AudioSource.VoiceRecognition, rate,
            Android.Media.ChannelIn.Mono, Android.Media.Encoding.Pcm16bit, Math.Max(min, rate));
        if (rec.State != Android.Media.State.Initialized) return null;
        var pcm = new short[total];
        rec.StartRecording();
        try
        {
            for (int got = 0; got < total;)
            {
                var n = rec.Read(pcm, got, total - got);
                if (n <= 0) return null;
                got += n;
            }
        }
        finally { rec.Stop(); }
        return pcm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _meter ??= Dispatcher.CreateTimer();
        _meter.Interval = TimeSpan.FromMilliseconds(500);
        _meter.Tick -= OnMeterTick;
        _meter.Tick += OnMeterTick;
        _meter.Start();
        _loading = true;
        WakeSwitch.IsToggled = AppSettings.WakeWordEnabled;
        SensitivityPicker.SelectedIndex = AppSettings.WakeSensitivity;
        _loading = false;
        UpdateWakeStatus();
        KeyEntry.Text = await AppSettings.GetApiKeyAsync() ?? "";
        NameEntry.Text = AppSettings.UserName;
        TitleEntry.Text = AppSettings.UserTitle;
        AutoListenSwitch.IsToggled = AppSettings.AutoListen;
        CountryEntry.Text = AppSettings.CountryCode;
        ModelEntry.Text = AppSettings.Model;
        VoiceEnginePicker.SelectedIndex = AppSettings.VoiceEngine;
        LanguagePicker.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => l.Code == AppSettings.Language));
    }

    private async Task SaveAsync()
    {
        await AppSettings.SetApiKeyAsync(KeyEntry.Text ?? "");
        AppSettings.UserName = NameEntry.Text ?? "";
        AppSettings.UserTitle = TitleEntry.Text ?? "";
        AppSettings.AutoListen = AutoListenSwitch.IsToggled;
        AppSettings.CountryCode = string.IsNullOrWhiteSpace(CountryEntry.Text) ? "91" : CountryEntry.Text;
        AppSettings.Model = string.IsNullOrWhiteSpace(ModelEntry.Text) ? Brain.GeminiClient.DefaultModel : ModelEntry.Text;
        if (VoiceEnginePicker.SelectedIndex >= 0 && VoiceEnginePicker.SelectedIndex != AppSettings.VoiceEngine) AppSettings.VoiceEngine = VoiceEnginePicker.SelectedIndex;
        if (LanguagePicker.SelectedIndex >= 0) AppSettings.Language = Languages[LanguagePicker.SelectedIndex].Code;
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(KeyEntry.Text))
        {
            await DisplayAlertAsync("Jarvis", "Please paste your Gemini API key first.", "OK");
            return;
        }
        await SaveAsync();
        await Navigation.PopAsync();
    }

    private async void OnTestClicked(object? sender, EventArgs e)
    {
        await SaveAsync();
        TestLabel.Text = "Testing…";
        try
        {
            TestLabel.Text = "✓ " + await new GeminiClient().TestAsync(KeyEntry.Text ?? "", CancellationToken.None);
            ModelEntry.Text = AppSettings.Model;
        }
        catch (Exception ex)
        {
            TestLabel.Text = "✗ " + ex.Message;
        }
    }

    private void OnMeterTick(object? sender, EventArgs e) => UpdateMeter();

    private void OnGetKeyClicked(object? sender, EventArgs e) => Droid.OpenUri("https://aistudio.google.com/apikey");

    // ---------------- "Hey Jarvis" wake word ----------------

    private async void OnWakeToggled(object? sender, ToggledEventArgs e)
    {
        if (_loading) return;

        if (!e.Value)
        {
            AppSettings.WakeWordEnabled = false;
            WakeControl.Stop();
            UpdateWakeStatus();
            return;
        }

        if (!await Droid.Ensure<Permissions.Microphone>())
        {
            await DisplayAlertAsync("Jarvis", "The wake word needs microphone permission.", "OK");
            _loading = true; WakeSwitch.IsToggled = false; _loading = false;
            return;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            await Droid.Ensure<Permissions.PostNotifications>();   // for the "Jarvis is listening" notification

        AppSettings.WakeWordEnabled = true;
        WakeControl.Start();
        UpdateWakeStatus();

        if (!CanDrawOverlays())
            await DisplayAlertAsync("One more step",
                "To pop up when the phone is locked or you're in another app, tap “1. Allow Display over other apps” and turn it on for Jarvis.", "OK");
    }

    private void OnSensitivityChanged(object? sender, EventArgs e)
    {
        if (_loading || SensitivityPicker.SelectedIndex < 0) return;
        AppSettings.WakeSensitivity = SensitivityPicker.SelectedIndex;
    }

    private void OnOverlayClicked(object? sender, EventArgs e) =>
        Droid.TryStart(new Android.Content.Intent(Android.Provider.Settings.ActionManageOverlayPermission,
            Android.Net.Uri.Parse("package:" + AppInfo.PackageName)));

    private void OnBatteryClicked(object? sender, EventArgs e)
    {
        var uri = Android.Net.Uri.Parse("package:" + AppInfo.PackageName);
        if (!Droid.TryStart(new Android.Content.Intent(Android.Provider.Settings.ActionRequestIgnoreBatteryOptimizations, uri)))
            Droid.TryStart(new Android.Content.Intent(Android.Provider.Settings.ActionIgnoreBatteryOptimizationSettings));
    }

    private static bool CanDrawOverlays() => Android.Provider.Settings.CanDrawOverlays(Platform.AppContext);

    private static bool IgnoresBatteryOptimizations()
    {
        var pm = (Android.OS.PowerManager?)Platform.AppContext.GetSystemService(Android.Content.Context.PowerService);
        return pm?.IsIgnoringBatteryOptimizations(AppInfo.PackageName) == true;
    }

    private void UpdateWakeStatus()
    {
        if (!AppSettings.WakeWordEnabled)
        {
            WakeStatusLabel.Text = "Off. Turn it on to say “Jarvis”.";
            return;
        }
        WakeStatusLabel.Text =
            $"{(WakeControl.IsRunning ? "✓ Listening for “Jarvis”" : "Starting…")}\n" +
            $"{(CanDrawOverlays() ? "✓" : "✗")} Display over other apps\n" +
            $"{(IgnoresBatteryOptimizations() ? "✓" : "✗")} Battery saver won't stop it";
    }

    private void OnDefaultAppsClicked(object? sender, EventArgs e)
    {
        if (!Droid.TryStart(new Android.Content.Intent("android.settings.MANAGE_DEFAULT_APPS_SETTINGS")))
            Droid.TryStart(new Android.Content.Intent(Android.Provider.Settings.ActionSettings));
    }

    protected override bool OnBackButtonPressed()
    {
        // On first run don't let the user leave without a key.
        return _firstRun && string.IsNullOrWhiteSpace(KeyEntry.Text) || base.OnBackButtonPressed();
    }
}
