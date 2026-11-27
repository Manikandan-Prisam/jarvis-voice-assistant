using System.Text.RegularExpressions;
using Jarvis;
using Jarvis.Brain;
using Jarvis.Tools;
using Jarvis.Voice;

// Usage:
//   Jarvis.exe                -> full voice mode (say "Jarvis" to wake)
//   Jarvis.exe --text         -> type instead of speaking (Jarvis still talks back)
//   Jarvis.exe --text --mute  -> type, and Jarvis only replies on screen

Native.SetProcessDPIAware();
Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.InputEncoding = System.Text.Encoding.UTF8;
Console.Title = "J.A.R.V.I.S.";

var textMode = args.Contains("--text", StringComparer.OrdinalIgnoreCase);
var mute = args.Contains("--mute", StringComparer.OrdinalIgnoreCase);

var config = Config.Load();
Ui.Banner();

using var speaker = new Speaker(config, enabled: !mute);

// ---- Brain check ----
var ollama = new OllamaClient(config) { ShowTimings = args.Contains("--debug", StringComparer.OrdinalIgnoreCase) };
Ui.Status($"Connecting to Ollama ({config.Model})...");
if (!await ollama.IsAliveAsync())
{
    Ui.Error("Ollama is not running. Open the Ollama app (or run 'ollama serve') and start me again.");
    return 1;
}
if (!await ollama.HasModelAsync())
{
    Ui.Error($"Model '{config.Model}' is not installed. Run:  ollama pull {config.Model}");
    return 1;
}

// ---- Ears ----
IUserChannel channel;
Transcriber? transcriber = null;
if (textMode)
{
    channel = new TextChannel(speaker);
}
else
{
    Ui.Status("Loading speech recognition...");
    try
    {
        transcriber = await Transcriber.CreateAsync(config);
        channel = new VoiceChannel(config, speaker, transcriber);
    }
    catch (Exception ex)
    {
        Ui.Error($"Voice input failed to start ({ex.Message}). Falling back to keyboard mode.");
        channel = new TextChannel(speaker);
        textMode = true;
    }
}

var memory = new MemoryStore(config.DataDir);
var tools = ToolRegistry.CreateDefault(new ToolContext(config, speaker, channel, memory));
var assistant = new Assistant(config, ollama, tools, memory);
var quick = new QuickCommands(config, tools);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// Pre-load the AI in the background so the first question isn't slow. Quick commands work immediately.
var warmUp = Task.Run(async () =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    try { await assistant.WarmUpAsync(cts.Token); Ui.Info($"(brain warmed up in {sw.Elapsed.TotalSeconds:0}s)"); }
    catch { /* not critical */ }
});

Ui.Info($"{tools.Names.Count()} skills loaded. Data folder: {config.DataDir}");
Ui.Info(textMode
    ? "Keyboard mode: type a request and press Enter. Type 'exit' to quit."
    : "Voice mode: say \"Jarvis\", wait for the reply, then speak your request.");
Ui.Info("To close me: say \"Jarvis\" then \"goodbye\" (or \"exit\"), or press Ctrl+C.");

var hour = DateTime.Now.Hour;
var partOfDay = hour < 12 ? "morning" : hour < 17 ? "afternoon" : "evening";
speaker.Say($"Good {partOfDay}, {config.UserTitle}. All systems are online.");

// ---- Main loop ----
while (!cts.IsCancellationRequested)
{
    string? heard;
    try { heard = await channel.ListenAsync(cts.Token); }
    catch (OperationCanceledException) { break; }

    if (heard is null) break;               // keyboard input closed
    heard = heard.Trim();
    if (heard.Length == 0) continue;

    if (IsExit(heard))
    {
        speaker.Say($"Goodbye, {config.UserTitle}. Powering down.");
        break;
    }

    string reply;
    try
    {
        // 1) Instant path for common commands.
        var quickReply = await quick.TryHandleAsync(heard);
        if (quickReply is not null)
        {
            assistant.RecordExchange(heard, quickReply);
            channel.Say(quickReply);
            continue;
        }

        // 2) Everything else goes to the AI.
        Ui.Status("Thinking...");
        if (!warmUp.IsCompleted)
        {
            Ui.Status("(still waking up my brain - the first answer takes a moment)");
            await warmUp;   // reuse the warm-up's work instead of doing it twice in parallel
        }
        reply = await assistant.HandleAsync(heard, cts.Token);
    }
    catch (OperationCanceledException) when (cts.IsCancellationRequested) { break; }
    catch (OperationCanceledException)
    {
        reply = $"My apologies, {config.UserTitle}, that took too long to think through. Please try again.";
    }
    catch (HttpRequestException)
    {
        reply = $"I've lost contact with my brain, {config.UserTitle}. Please check that Ollama is running.";
    }
    catch (Exception ex)
    {
        Ui.Error(ex.Message);
        reply = $"Something went wrong, {config.UserTitle}. The details are on screen.";
    }
    channel.Say(reply);
}

transcriber?.Dispose();
(channel as IDisposable)?.Dispose();
return 0;

static bool IsExit(string text)
{
    var raw = Regex.Replace(text.ToLowerInvariant(), @"[^a-z ]", " ");
    raw = Regex.Replace(raw, @"\s+", " ").Trim();

    // "close jarvis", "shut down jarvis", "exit jarvis", "turn off jarvis" ...
    // (whole sentence only - "jarvis close chrome" must NOT close Jarvis)
    if (Regex.IsMatch(raw, @"^((ok|okay|hey) )?(close|exit|quit|stop|shut ?down|turn off|switch off|bye|goodbye|good bye)( you)? jarvis$|^jarvis (close|exit|quit|shut ?down|turn off|switch off|bye|goodbye|good bye)( yourself)?$"))
        return true;

    var t = raw.Replace("jarvis", "").Trim();
    return t is "exit" or "quit" or "close" or "goodbye" or "good bye" or "bye" or "bye bye" or "go to sleep"
        or "stop listening" or "power down" or "shut yourself down" or "close yourself" or "turn yourself off"
        or "thats all" or "that is all" or "thats all for now" or "you can go" or "see you" or "see you later";
}
