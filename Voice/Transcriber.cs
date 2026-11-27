using System.Text;
using System.Text.RegularExpressions;
using NAudio.Wave;
using Whisper.net;

namespace Jarvis.Voice;

/// <summary>Offline speech-to-text using Whisper (whisper.cpp). Downloads the model on first run.</summary>
public sealed partial class Transcriber : IDisposable
{
    private readonly WhisperFactory _factory;
    private readonly WhisperProcessor _processor;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private Transcriber(string modelPath)
    {
        _factory = WhisperFactory.FromPath(modelPath);
        _processor = _factory.CreateBuilder().WithLanguage("en").Build();
    }

    public static async Task<Transcriber> CreateAsync(Config config)
    {
        var dir = Path.Combine(config.DataDir, "models");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"ggml-{config.WhisperModel}.bin");

        if (!File.Exists(file))
        {
            var url = $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-{config.WhisperModel}.bin";
            Ui.Status($"Downloading Whisper model '{config.WhisperModel}' (one time only)...");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? 0;
            var tmp = file + ".part";
            await using (var src = await resp.Content.ReadAsStreamAsync())
            await using (var dst = File.Create(tmp))
            {
                var buf = new byte[1 << 16];
                long read = 0; int n, lastPct = -1;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    read += n;
                    if (total > 0 && (int)(read * 100 / total) is var pct && pct / 10 != lastPct / 10)
                    {
                        lastPct = pct;
                        Ui.Info($"   {pct}%  ({read / 1_048_576} MB of {total / 1_048_576} MB)");
                    }
                }
            }
            File.Move(tmp, file, overwrite: true);
        }

        return new Transcriber(file);
    }

    public async Task<string> TranscribeAsync(byte[] pcm16kMono, CancellationToken ct = default)
    {
        using var wav = new MemoryStream();
        await using (var writer = new WaveFileWriter(new NonClosingStream(wav), SpeechRecorder.Format))
            writer.Write(pcm16kMono, 0, pcm16kMono.Length);
        wav.Position = 0;

        await _gate.WaitAsync(ct);
        try
        {
            var sb = new StringBuilder();
            await foreach (var segment in _processor.ProcessAsync(wav, ct))
                sb.Append(segment.Text);
            return Clean(sb.ToString());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Remove Whisper's non-speech tags like [BLANK_AUDIO] or (music).</summary>
    private static string Clean(string text)
    {
        text = NonSpeech().Replace(text, " ");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        // Whisper sometimes "hears" these on pure silence.
        return text.TrimEnd('.', '!', '?').ToLowerInvariant() is "you" or "thank you" or "thanks for watching" ? "" : text;
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*")] private static partial Regex NonSpeech();

    public void Dispose()
    {
        _processor.Dispose();
        _factory.Dispose();
    }

    /// <summary>Keeps the MemoryStream open after WaveFileWriter is disposed (which finalises the WAV header).</summary>
    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) { /* don't close inner */ }
    }
}
