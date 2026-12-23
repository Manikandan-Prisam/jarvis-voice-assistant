# J.A.R.V.I.S. — personal voice assistant (C# / .NET 10 / Ollama)

> **Two versions in this repo:** the Windows desktop assistant (this folder) and the
> **[Android app in `mobile/`](mobile/)** — offline "Jarvis" wake word, personal voice training,
> Gemini function calling over 32 phone tools.

Say **"Jarvis"**, wait for **"Yes, sir?"**, then speak your request. Everything runs locally:
your voice is transcribed offline by Whisper and the brain is a local Ollama model.

```
Mic ─► Wake word "Jarvis" (Windows speech) ─► Record until you stop talking (NAudio)
    ─► Speech-to-text (Whisper, offline) ─► Brain (Ollama + tool calling)
    ─► Tools (apps, volume, web, files, PowerShell...) ─► Voice reply (Windows TTS)
```

## Run

```powershell
cd D:\Jarvis
dotnet run                    # full voice mode
dotnet run -- --text          # type requests, Jarvis speaks the answers
dotnet run -- --text --mute   # type, answers only on screen
```

Ollama must be running (open the Ollama app). The first voice run downloads the Whisper model (~150 MB)
to `Documents\Jarvis\models`.

After Jarvis answers, it listens for ~6 seconds for a follow-up — no need to say "Jarvis" again.
Say **"goodbye"** / **"exit"** or press **Ctrl+C** to quit.

## Things you can say

| Area | Examples |
|---|---|
| Apps | "open chrome", "open VS Code", "close notepad", "what apps are open?" |
| Volume / media | "volume up", "set volume to 40", "mute", "pause the music", "next song" |
| Power | "lock my PC", "put the computer to sleep", "restart", "shutdown", "cancel shutdown" *(asks to confirm)* |
| System | "how is my PC doing?", "battery level", "take a screenshot", "set brightness to 70" |
| Keyboard | "type hello world", "press ctrl+s", "press alt+tab", "show desktop" |
| Files | "open downloads", "open D drive", "find files named invoice", "open that file" |
| Web | "weather in Chennai", "latest news", "cricket news", "who is APJ Abdul Kalam", "search Google for…", "play Believer on YouTube", "open gmail.com" |
| Productivity | "remind me in 10 minutes to call mom", "take a note: …", "read my notes", "what's on my clipboard?" |
| Memory | "remember that my birthday is 5 May", "forget my birthday" |
| Anything else | "turn off Wi-Fi", "what's my IP address?", "create a folder called Projects on the desktop" → uses **PowerShell** (asks before running) |

## Settings — `jarvis.json`

| Setting | Meaning |
|---|---|
| `Model` | Ollama model. `llama3.2` works; **`qwen2.5:3b`** (similar speed) or **`qwen2.5:7b` / `llama3.1:8b`** (smarter, slower) pick tools more reliably. `ollama pull <name>` first. |
| `UserName`, `UserTitle` | How Jarvis addresses you ("sir", "boss", your name...). |
| `VoiceName`, `SpeechRate` | Windows voice ("David", "Zira", or any installed voice) and speed (-10..10). |
| `WakeWordConfidence` | Raise (0.85) if Jarvis wakes up by mistake; lower (0.6) if it doesn't hear "Jarvis". |
| `WhisperModel` | `base.en` (fast). `small.en` is more accurate for accents but slower. |
| `MinSpeechLevel` | Microphone loudness that counts as speech. Lower it if recording stops too early, raise it in noisy rooms. |
| `ConfirmPowerShell` | Ask before running PowerShell commands (recommended: `true`). |
| `NewsRegion` | Country code for news (IN, US, GB...). |

Tip: a male British voice makes it feel much more like JARVIS. Install one via
*Settings → Time & language → Speech → Add voices → English (United Kingdom)* — then set `"VoiceName": "George"`.

## Project layout

```
Program.cs              main loop (listen → think → act → speak)
Brain/Assistant.cs      conversation + tool-calling loop, JARVIS personality prompt
Brain/OllamaClient.cs   Ollama /api/chat client
Voice/Channels.cs       wake word, follow-up listening, yes/no confirmations
Voice/SpeechRecorder.cs microphone recording with silence detection
Voice/Transcriber.cs    Whisper speech-to-text
Voice/Speaker.cs        text-to-speech
Tools/*.cs              every skill (add your own here)
```

## Adding a new skill

In any `Tools/*Tools.cs` file:

```csharp
r.Add(new Tool
{
    Name = "open_emerge",
    Description = "Open the Emerge application.",
    Run = _ => { Shell.Open("https://your-emerge-url"); return Task.FromResult("Opened Emerge."); },
});
```

The model reads `Description` to decide when to use it — write it clearly.

## Safety

* Shutdown / restart / sign out / sleep / force-close / PowerShell always ask "Yes or no?" first.
* `type_text` and `press_keys` only run if your request actually mentions typing / pressing keys.
* Data is stored in `Documents\Jarvis` (memory.json, notes.txt, models).
