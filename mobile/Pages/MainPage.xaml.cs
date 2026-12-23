using System.Collections.ObjectModel;
using JarvisMobile.Brain;
using JarvisMobile.Core;
using JarvisMobile.Tools;
using JarvisMobile.Voice;

namespace JarvisMobile;

/// <summary>
/// Main screen: chat + mic.
/// Flow: ("Hey Jarvis" / mic tap / assistant button) → listen → ask Gemini (with phone tools) → show + speak → listen again.
/// While a conversation runs, the background wake-word service is paused so the speech recognizer gets the mic.
/// </summary>
public partial class MainPage : ContentPage
{
    private readonly ObservableCollection<ChatMessage> _messages = [];
    private readonly SpeechInput _ears = new();
    private readonly SpeechOutput _voice = new();
    private readonly Assistant _brain;
    private readonly int _skillCount;
    private bool _busy;           // waiting for Gemini
    private bool _inConversation; // listen/think/speak loop running
    private bool _stopRequested;

    public MainPage()
    {
        InitializeComponent();
        ChatList.ItemsSource = _messages;

        var memory = new MemoryStore();
        var tools = ToolRegistry.Create(new ToolContext(ConfirmAsync, memory));
        _skillCount = tools.Count;
        _brain = new Assistant(new GeminiClient(), tools, memory);
        _brain.ToolUsed += line => MainThread.BeginInvokeOnMainThread(() => Add(line, MessageKind.Tool));

        _ears.Partial += text => MainThread.BeginInvokeOnMainThread(() => StatusLabel.Text = "“" + text + "”");
        _ears.Level += level => MainThread.BeginInvokeOnMainThread(() => MicGlow.Scale = 1 + level * 0.35);
        _ears.Understanding += () => MainThread.BeginInvokeOnMainThread(() => SetStatus("Understanding…"));

        AssistLauncher.Requested += () => MainThread.BeginInvokeOnMainThread(async () =>
        {
            AssistLauncher.Consume();
            await ConversationAsync(greet: true);
        });
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (string.IsNullOrWhiteSpace(await AppSettings.GetApiKeyAsync()))
        {
            await Navigation.PushAsync(new SettingsPage(firstRun: true));
            return;
        }

        if (_messages.Count == 0)
            Add($"Good {PartOfDay()}, {AppSettings.UserTitle}. All systems are online.", MessageKind.Jarvis);

        // (Re)start "Hey Jarvis" listening - allowed now because the app is on screen.
        if (AppSettings.WakeWordEnabled && !_inConversation) WakeControl.Start();
        UpdateSubtitle();

        if (AssistLauncher.Consume()) await ConversationAsync(greet: true);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        StopConversation();
    }

    // ---------------- UI events ----------------

    private async void OnMicTapped(object? sender, TappedEventArgs e)
    {
        if (_inConversation)
        {
            StopConversation();   // second tap = stop
            return;
        }
        await ConversationAsync(greet: false);
    }

    private async void OnSendClicked(object? sender, EventArgs e)
    {
        var text = InputEntry.Text?.Trim();
        if (string.IsNullOrEmpty(text) || _busy || _inConversation) return;
        InputEntry.Text = "";
        InputEntry.Unfocus();

        _inConversation = true;
        await WakeControl.PauseAsync();   // so Jarvis's own voice can't trigger "Hey Jarvis"
        try { await HandleAsync(text); }
        finally { EndConversation(); }
    }

    private async void OnSettingsClicked(object? sender, EventArgs e) => await Navigation.PushAsync(new SettingsPage(firstRun: false));

    private void OnNewChatClicked(object? sender, EventArgs e)
    {
        _brain.Reset();
        _messages.Clear();
        Add($"Fresh start, {AppSettings.UserTitle}. How can I help?", MessageKind.Jarvis);
    }

    // ---------------- conversation loop ----------------

    private async Task ConversationAsync(bool greet)
    {
        if (_inConversation || _busy) return;

        if (!await Droid.Ensure<Permissions.Microphone>())
        {
            Add("I need microphone permission to hear you.", MessageKind.Error);
            return;
        }

        _inConversation = true;
        _stopRequested = false;
        _voice.Stop();
        await WakeControl.PauseAsync();
        try
        {
            if (greet) await SayAsync($"Yes, {AppSettings.UserTitle}?", addToChat: false);

            var firstTurn = true;
            var retriedEmpty = false;
            while (!_stopRequested)
            {
                SetListeningUi(true);
                string? heard;
                try { heard = await _ears.ListenAsync(AppSettings.Language); }
                finally { SetListeningUi(false); }

                if (_stopRequested) break;

                // "Hey Jarvis" said again (or only the wake phrase) is not a command: just keep listening.
                var command = StripWakePhrase(heard);
                if (heard is not null && command.Length == 0 && !retriedEmpty)
                {
                    retriedEmpty = true;
                    await SayAsync($"Yes, {AppSettings.UserTitle}?", addToChat: false);
                    continue;
                }

                if (command.Length == 0)
                {
                    // Woken by the wake word but nobody spoke: probably a false wake-up - go back to sleep quietly.
                    if (greet && firstTurn && heard is null && _ears.LastProblem == "I didn't hear anything")
                        break;
                    // First turn: give the user one more chance, then say why nothing happened.
                    if (firstTurn && !retriedEmpty && _ears.LastProblem != "stopped")
                    {
                        retriedEmpty = true;
                        await SayAsync($"Sorry, I didn't catch that, {AppSettings.UserTitle}. Go ahead.", addToChat: false);
                        continue;
                    }
                    if (firstTurn && _ears.LastProblem is { Length: > 0 } problem && problem != "stopped")
                        await SayAsync($"Sorry, {AppSettings.UserTitle} - {problem}.");
                    break;
                }
                heard = command;
                firstTurn = false;
                retriedEmpty = false;
                if (!await HandleAsync(heard)) break;                            // "bye" ends it
                if (!AppSettings.AutoListen) break;
            }
        }
        catch (Exception ex)
        {
            Add(ex.Message, MessageKind.Error);
        }
        finally
        {
            EndConversation();
        }
    }

    /// <returns>false when the user ended the conversation.</returns>
    private async Task<bool> HandleAsync(string text)
    {
        Add(text, MessageKind.User);

        if (IsGoodbye(text))
        {
            await SayAsync($"Very well, {AppSettings.UserTitle}. Just say Jarvis when you need me.");
            MainThread.BeginInvokeOnMainThread(() => Platform.CurrentActivity?.MoveTaskToBack(true));   // go to sleep: leave the screen, keep listening for "Jarvis"
            return false;
        }

        _busy = true;
        SetStatus("Thinking…");
        string reply;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            reply = await Task.Run(() => _brain.AskAsync(text, cts.Token));
        }
        catch (Exception ex) when (Net.IsNetworkError(ex))
        {
            Net.Log("HandleAsync network error: " + ex);
            reply = Connectivity.Current.NetworkAccess == NetworkAccess.Internet
                ? $"The connection to Google dropped, {AppSettings.UserTitle}. Please say that again."
                : $"I can't reach the internet right now, {AppSettings.UserTitle}. Please check your mobile data or Wi-Fi.";
        }
        catch (OperationCanceledException)
        {
            reply = $"That took too long, {AppSettings.UserTitle}. Please try again.";
        }
        catch (Exception ex)
        {
            reply = ex.Message;
        }
        finally
        {
            _busy = false;
        }

        await SayAsync(reply);
        return true;
    }

    private void StopConversation()
    {
        _stopRequested = true;
        _ears.Stop();
        _voice.Stop();
        SetStatus("");
    }

    private void EndConversation()
    {
        _inConversation = false;
        SetListeningUi(false);
        SetStatus("");
        WakeControl.Resume();
        UpdateSubtitle();
    }

    private async Task SayAsync(string text, bool addToChat = true)
    {
        if (addToChat) Add(text, MessageKind.Jarvis);
        SetStatus("Speaking…  (tap the mic to stop)");
        await _voice.SpeakAsync(text);
        SetStatus("");
    }

    /// <summary>Used by tools before risky actions (calls, SMS...).</summary>
    private Task<bool> ConfirmAsync(string question) =>
        MainThread.InvokeOnMainThreadAsync(() => DisplayAlertAsync("Jarvis", question, "Yes", "No"));

    // ---------------- helpers ----------------

    private void Add(string text, MessageKind kind)
    {
        _messages.Add(new ChatMessage { Text = text, Kind = kind });
        ChatList.ScrollTo(_messages.Count - 1, position: ScrollToPosition.End, animate: true);
    }

    private void SetStatus(string text) => StatusLabel.Text = text;

    private void UpdateSubtitle() =>
        SubtitleLabel.Text = $"Online · {_skillCount} skills · " +
                             (AppSettings.WakeWordEnabled ? "say “Jarvis”" : "tap the mic");

    private void SetListeningUi(bool listening)
    {
        SetStatus(listening ? "Listening…" : "");
        MicIcon.Text = listening ? "■" : "🎙";
        MicGlow.Fill = new SolidColorBrush(Color.FromArgb(listening ? "#6622D3EE" : "#3322D3EE"));
        if (!listening) MicGlow.Scale = 1;
        HeaderCore.Fill = new SolidColorBrush(Color.FromArgb(listening ? "#E0FBFF" : "#22D3EE"));
    }

    /// <summary>"Hey Jarvis, what's the time" → "what's the time"; "hey jarvis" → "".</summary>
    private static string StripWakePhrase(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = System.Text.RegularExpressions.Regex.Replace(text.Trim(),
            @"^(hey|hi|ok|okay|hello|a)?[\s,]*(jarvis|jarvi|travis)[\s,.!?]*", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return t.Trim();
    }

    private static bool IsGoodbye(string text)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(text.ToLowerInvariant().Replace("jarvis", "").Replace(",", " ").Replace(".", " ").Replace("!", " "), @"\s+", " ").Trim();
        if (t is "bye" or "goodbye" or "good bye" or "stop" or "stop listening" or "that's all" or "thats all"
            or "thank you that's all" or "nothing" or "cancel" or "exit" or "poitu vaa" or "bye bye"
            or "thank you" or "thanks" or "ok thanks" or "okay thanks" or "that's it" or "done" or "sleep" or "rest")
            return true;
        // "go to sleep", "you can sleep now", "sleep mode", Tamil "thoongu" / "poi thoongu"...
        return SleepWords().IsMatch(t);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(ok|okay|please|now|you can|you may|ok you can)?\s*(go to sleep|go and sleep|sleep mode|sleep now|sleep|good ?night|th(o|u)o?ngu|poi th(o|u)o?ngu|go offline)\s*(now|please|jarvis)?$")]
    private static partial System.Text.RegularExpressions.Regex SleepWords();

    private static string PartOfDay() => DateTime.Now.Hour switch { < 12 => "morning", < 17 => "afternoon", _ => "evening" };
}
