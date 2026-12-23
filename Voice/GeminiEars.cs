using System.Text.Json.Nodes;
using Android.Media;
using JarvisMobile.Brain;
using JarvisMobile.Core;

namespace JarvisMobile.Voice;

/// <summary>
/// Jarvis's own ears - no dependency on the phone's speech-recognition service (which is missing or broken
/// on many Xiaomi/Redmi phones): records the microphone directly, detects when you start and stop talking,
/// and lets Gemini write down what was said.
/// </summary>
public sealed class GeminiEars
{
    private const int Rate = 16000;
    private const int Chunk = Rate / 10;                  // 100 ms
    private static readonly GeminiClient Gemini = new(TimeSpan.FromSeconds(65));

    public event Action<float>? Level;

    /// <summary>Records one utterance. Returns 16-bit mono WAV bytes, or null (problem says why).</summary>
    public Task<(byte[]? Wav, string Problem)> RecordAsync(CancellationToken ct) => Task.Run(() => Record(ct), CancellationToken.None);

    private (byte[]?, string) Record(CancellationToken ct)
    {
        var minBuf = AudioRecord.GetMinBufferSize(Rate, ChannelIn.Mono, Encoding.Pcm16bit);
        AudioRecord? rec = null;
        foreach (var source in new[] { AudioSource.VoiceRecognition, AudioSource.Mic })
        {
            try
            {
                rec = new AudioRecord(source, Rate, ChannelIn.Mono, Encoding.Pcm16bit, Math.Max(minBuf, Chunk * 2 * 4));
                if (rec.State == State.Initialized) break;
                rec.Release();
            }
            catch (Exception ex) { Net.Log("AudioRecord " + source + ": " + ex.Message); }
            rec = null;
        }
        if (rec is null) return (null, "I couldn't open the microphone - another app may be using it");

        var all = new List<short>(Rate * 10);
        var buf = new short[Chunk];
        try
        {
            rec.StartRecording();
            Func<short[], int, int, int> read = (b, off, len) => rec.Read(b, off, len);
#if DEBUG
            // Emulator testing only: feed files/test_audio.wav (16 kHz mono) as if it came from the mic, then silence.
            var testWav = Path.Combine(FileSystem.AppDataDirectory, "test_audio.wav");
            if (File.Exists(testWav))
            {
                var bytes = File.ReadAllBytes(testWav);
                var pos = 44;
                read = (b, off, len) =>
                {
                    Thread.Sleep(len * 1000 / Rate);
                    for (int i = 0; i < len; i++, pos += 2) b[off + i] = pos + 1 < bytes.Length ? BitConverter.ToInt16(bytes, pos) : (short)0;
                    return len;
                };
            }
#endif
            double noise = double.MaxValue;
            int chunks = 0, loudRun = 0, quietRun = 0, speechStartChunk = -1;

            while (!ct.IsCancellationRequested)
            {
                int got = 0;
                while (got < Chunk && !ct.IsCancellationRequested)
                {
                    var n = read(buf, got, Chunk - got);
                    if (n <= 0) return (null, "the microphone stopped giving sound (error " + n + ")");
                    got += n;
                }
                if (got < Chunk) break;
                all.AddRange(buf);
                chunks++;

                double sum = 0;
                foreach (var s in buf) sum += s * (double)s;
                var rms = Math.Sqrt(sum / Chunk);
                Level?.Invoke((float)Math.Clamp(rms / 3000, 0, 1));

                // Background noise = quietest 100 ms so far (capped, so talking straight away still works);
                // speech = clearly louder than that. Tested with quiet voices and noisy rooms.
                noise = Math.Min(noise, Math.Min(rms, 300));
                var threshold = Math.Max(noise * 3, 250);

                if (speechStartChunk < 0)
                {
                    loudRun = rms > threshold ? loudRun + 1 : 0;
                    if (loudRun >= 2) speechStartChunk = chunks - 2;
                    else if (chunks > 80) return (null, "I didn't hear anything");     // 8 s of silence
                }
                else
                {
                    quietRun = rms < threshold * 0.8 ? quietRun + 1 : 0;
                    if (quietRun >= 12) break;                                           // 1.2 s pause = done
                    if (chunks - speechStartChunk > 150) break;                          // 15 s max
                }
            }

            if (ct.IsCancellationRequested) return (null, "stopped");
            if (speechStartChunk < 0) return (null, "I didn't hear anything");

            var from = Math.Max(0, (speechStartChunk - 4) * Chunk);                      // keep 0.4 s before speech
            return (ToWav(all.GetRange(from, all.Count - from)), "");
        }
        finally
        {
            try { rec.Stop(); } catch { }
            rec.Release();
        }
    }

    /// <summary>Speech → text with Gemini. Returns null if nothing intelligible was said.</summary>
    public static async Task<string?> TranscribeAsync(byte[] wav, string language, CancellationToken ct)
    {
        var key = await AppSettings.GetApiKeyAsync() ?? "";
        var lang = language switch
        {
            "ta-IN" => "The speaker uses Tamil (write Tamil in Tamil script) and English (write English words in English).",
            "hi-IN" => "The speaker uses Hindi and English.",
            _ => "The speaker uses English with an Indian accent, sometimes mixed with Tamil words (Tanglish). " +
                 "Always write in English (Latin) letters - write Tamil words as Tanglish, never in Tamil, Hindi or any other script.",
        };
        var prompt = "You are a speech-to-text engine for a voice assistant called Jarvis. Write down exactly what the speaker says. " +
                     lang + " Output ONLY the transcript - no quotes, no comments, no answers to the question. " +
                     "If there is no clear human speech, output exactly: <none>";

        var contents = new JsonArray(new JsonObject
        {
            ["role"] = "user",
            ["parts"] = new JsonArray(
                new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = "audio/wav", ["data"] = Convert.ToBase64String(wav) } },
                new JsonObject { ["text"] = "Transcribe this audio." }),
        });

        var content = await Gemini.GenerateAsync(key, prompt, contents, new JsonArray(), ct);
        var text = string.Concat((content["parts"] as JsonArray ?? new JsonArray()).Select(p => p?["text"]?.ToString())).Trim().Trim('"', '“', '”');
        Net.Log($"Gemini heard: {text}");
        return text.Length == 0 || text.Contains("<none>", StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    private static byte[] ToWav(List<short> samples)
    {
        var dataLen = samples.Count * 2;
        using var ms = new MemoryStream(44 + dataLen);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + dataLen); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(dataLen);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }
}
