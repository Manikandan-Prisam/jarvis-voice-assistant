# J.A.R.V.I.S. Mobile — Android voice assistant (.NET MAUI + Gemini)

Say **"Jarvis"** — even with the phone locked — and it wakes up, asks *"Yes, sir?"*, understands what you say
with Google Gemini and does it on the phone: calls, WhatsApp, alarms, timers, flashlight, volume, maps, weather,
news, opening apps and more. Say **"go to sleep"** and it goes back to listening in the background.

```
 "Jarvis" ──► offline wake word (ONNX Runtime) ──► record your command
          ──► speech to text (phone engine, or Gemini audio as a fallback)
          ──► Gemini function calling ──► phone tools (Android intents and APIs)
          ──► reply on screen + spoken with TextToSpeech ──► keeps listening (conversation mode)
```

## Features

| | |
|---|---|
| **Offline wake word** | `Voice/WakeWordDetector.cs` is a C# port of the [openWakeWord](https://github.com/dscripka/openWakeWord) streaming pipeline (mel-spectrogram → speech embedding → classifier): three small ONNX models run with ONNX Runtime in a foreground microphone service. Nothing is sent anywhere until the wake word is heard. |
| **Personal voice training** | The stock model is trained on "Hey Jarvis" in other people's voices, so a lone "Jarvis" in an Indian accent scored only 0.05–0.35. `Voice/WakeTemplates.cs` records the user saying "Jarvis" three times, keeps the speech-embedding sequence of each, and matches live audio with DTW + cosine distance, fused with a small model score so similar words ("Service", "Nervous") are rejected. Desktop test: 30 of 32 cases correct. |
| **Robust speech to text** | Tries the phone's on-device, Google and system recognizers in turn, remembers the ones that don't work on this phone, and falls back to recording the mic itself (energy-based start/stop detection) and letting Gemini transcribe the audio. |
| **32 phone tools** | Call / dial, SMS (compose), WhatsApp, contacts lookup, alarms, timers, calendar, Google Maps navigation, camera, flashlight, volume, ringer mode, media keys, settings pages, battery and phone status, clipboard, notes, weather, news, web search, long-term memory. Risky actions ask for confirmation first. |
| **Gemini, hardened for the free tier** | Defaults to Flash-Lite, rotates to another model on 429 quota, 5xx or timeouts, retries dropped connections (`SocketsHttpHandler`), keeps thought signatures in the history. |
| **Sleep phrases** | "go to sleep", "good night", "thoongu", "bye"… end the conversation and send the app to the background, still listening for "Jarvis". |
| **Language** | Replies in English by default, Tanglish when you speak Tanglish; Tamil voice for Tamil text. |

## Build

Requirements: .NET 10 SDK with the MAUI Android workload, Android SDK + JDK 17.

```powershell
dotnet workload install maui-android
dotnet build -c Release -f net10.0-android      # APK in bin/Release/net10.0-android/
```

Install the APK on the phone, open Jarvis and paste a free Gemini API key from
https://aistudio.google.com/apikey (stored in Android's encrypted SecureStorage). Then in Settings:

1. Turn on the **"Jarvis" wake word** and allow *Display over other apps* and *no battery restrictions*.
2. Press **Train my voice** and say "Jarvis" three times.
3. Xiaomi / MIUI: lock Jarvis in Recent apps, otherwise "Clear all" kills the listening service.

## Things I learned debugging it on a real phone

Tested over `adb logcat` on a Redmi Note 11 Pro (Android 13, MIUI, microG instead of the Google app):

- **"Not responding" freezes** came from loading 1,300 contacts and 264 app labels on the UI thread — moved to a background thread with a single filtered contacts query.
- **All four phone speech engines answered "no match"** on that phone, hence the engine rotation and the Gemini audio fallback.
- **MIUI "OneKeyClean"** kills background apps; the fix is user-side (lock the app in Recents).
- Diagnostics are built in: the wake service logs its score, voice-match distance and mic level (`adb logcat -s JarvisWake JarvisNet`), and Settings shows a live meter.

## Project layout

```
Brain/      GeminiClient (model rotation, retries), Assistant (function-calling loop, system prompt)
Voice/      WakeWordDetector, WakeTemplates (voice training), SpeechInput, GeminiEars, SpeechOutput
Tools/      ToolRegistry + PhoneTools, DeviceTools, WebTools
Platforms/  Android: MainActivity, WakeWordService (foreground mic service), WakeControl
Pages/      MainPage (chat + mic), SettingsPage
```

## Credits

Wake-word models from [openWakeWord](https://github.com/dscripka/openWakeWord) by David Scripka
(the pre-trained "hey jarvis" model is licensed CC BY-NC-SA 4.0 — non-commercial use).
