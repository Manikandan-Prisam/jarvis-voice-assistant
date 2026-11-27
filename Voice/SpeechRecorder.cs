using NAudio.Wave;

namespace Jarvis.Voice;

/// <summary>Records one spoken sentence from the default microphone: starts when you talk, stops when you go quiet.</summary>
public sealed class SpeechRecorder(Config config)
{
    public static readonly WaveFormat Format = new(16000, 16, 1);

    private const int SilenceToStopMs = 1200;
    private const int MaxUtteranceMs = 20000;

    /// <returns>16 kHz mono PCM, or null if nobody spoke within <paramref name="waitForSpeech"/>.</returns>
    public async Task<byte[]?> RecordAsync(TimeSpan waitForSpeech, CancellationToken ct)
    {
        using var waveIn = new WaveIn { WaveFormat = Format, BufferMilliseconds = 50 };
        var buffer = new MemoryStream();
        var sync = new object();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        double noiseSum = 0;
        int calibrationFrames = 0, silenceMs = 0, waitedMs = 0, totalMs = 0;
        bool speaking = false;

        waveIn.DataAvailable += (_, e) =>
        {
            if (done.Task.IsCompleted) return;
            var level = Rms(e.Buffer, e.BytesRecorded);
            var ms = e.BytesRecorded * 1000 / Format.AverageBytesPerSecond;

            lock (sync) buffer.Write(e.Buffer, 0, e.BytesRecorded);

            // First ~200 ms: measure background noise.
            if (calibrationFrames < 4)
            {
                noiseSum += level;
                calibrationFrames++;
                return;
            }

            var threshold = Math.Max(noiseSum / calibrationFrames * 2.5, config.MinSpeechLevel);
            totalMs += ms;

            if (level > threshold)
            {
                speaking = true;
                silenceMs = 0;
            }
            else if (speaking) silenceMs += ms;
            else waitedMs += ms;

            if (speaking && silenceMs >= SilenceToStopMs) done.TrySetResult(true);
            else if (totalMs >= MaxUtteranceMs) done.TrySetResult(speaking);
            else if (!speaking && waitedMs >= waitForSpeech.TotalMilliseconds) done.TrySetResult(false);
        };
        waveIn.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null) done.TrySetException(e.Exception);
            else done.TrySetResult(speaking);
        };

        waveIn.StartRecording();
        bool gotSpeech;
        using (ct.Register(() => done.TrySetCanceled()))
        {
            try { gotSpeech = await done.Task; }
            finally { waveIn.StopRecording(); }
        }

        if (!gotSpeech) return null;
        lock (sync) return buffer.ToArray();
    }

    private static double Rms(byte[] data, int count)
    {
        if (count < 2) return 0;
        double sum = 0;
        int samples = count / 2;
        for (int i = 0; i < samples; i++)
        {
            short s = BitConverter.ToInt16(data, i * 2);
            sum += s * (double)s;
        }
        return Math.Sqrt(sum / samples);
    }
}
