using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace JarvisMobile.Voice;

/// <summary>
/// "Hey Jarvis" detector - a C# port of openWakeWord's streaming pipeline (https://github.com/dscripka/openWakeWord).
/// Runs fully offline with ONNX Runtime. Feed it 16 kHz mono 16-bit audio in 80 ms chunks (1280 samples).
///
///   audio (1280 + 480 overlap) → melspectrogram.onnx → 32-bin mel frames (x/10 + 2)
///   last 76 mel frames          → embedding_model.onnx → one 96-value embedding per chunk
///   last 16 embeddings          → hey_jarvis.onnx      → score 0..1
/// </summary>
public sealed class WakeWordDetector : IDisposable
{
    public const int SampleRate = 16000;
    public const int ChunkSamples = 1280;          // 80 ms
    private const int Overlap = 160 * 3;           // 30 ms of previous audio (window overlap)
    private const int MelBins = 32;
    private const int MelWindow = 76;              // mel frames per embedding
    private const int EmbeddingSize = 96;
    private const int MaxMelFrames = 970;
    private const int MaxFeatures = 120;

    private readonly InferenceSession _melModel, _embeddingModel, _wakeModel;
    private readonly string _melInput, _embeddingInput, _wakeInput;
    private readonly int _wakeFrames;

    private readonly List<float[]> _mel = [];
    private readonly List<float[]> _features = [];
    private readonly float[] _previous = new float[Overlap];

    /// <summary>The speech embedding computed by the last <see cref="Process"/> call (used for personal wake-word matching).</summary>
    public float[]? LastEmbedding { get; private set; }

    public WakeWordDetector(byte[] melspectrogram, byte[] embedding, byte[] wakeWord)
    {
        var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _melModel = new InferenceSession(melspectrogram, options);
        _embeddingModel = new InferenceSession(embedding, options);
        _wakeModel = new InferenceSession(wakeWord, options);

        _melInput = _melModel.InputMetadata.Keys.First();
        _embeddingInput = _embeddingModel.InputMetadata.Keys.First();
        _wakeInput = _wakeModel.InputMetadata.Keys.First();
        var dims = _wakeModel.InputMetadata[_wakeInput].Dimensions;
        _wakeFrames = dims.Length > 1 && dims[1] > 0 ? dims[1] : 16;

        Reset();
    }

    /// <summary>Clears the audio history (call after a pause, so old audio can't trigger).</summary>
    public void Reset()
    {
        _mel.Clear();
        _features.Clear();
        Array.Clear(_previous);
        for (int i = 0; i < MelWindow; i++) _mel.Add(Enumerable.Repeat(1f, MelBins).ToArray());
    }

    /// <summary>Processes exactly <see cref="ChunkSamples"/> samples; returns the "Hey Jarvis" score (0..1).</summary>
    public float Process(ReadOnlySpan<short> chunk)
    {
        if (chunk.Length != ChunkSamples) throw new ArgumentException($"Expected {ChunkSamples} samples.");

        // 1) Mel spectrogram over the new chunk plus a little previous audio.
        var audio = new float[Overlap + ChunkSamples];
        _previous.CopyTo(audio, 0);
        for (int i = 0; i < ChunkSamples; i++) audio[Overlap + i] = chunk[i];   // raw int16 values as float (like openWakeWord)
        Array.Copy(audio, audio.Length - Overlap, _previous, 0, Overlap);

        var melValues = Run(_melModel, _melInput, audio, [1, audio.Length]);
        for (int f = 0; f + MelBins <= melValues.Length; f += MelBins)
        {
            var frame = new float[MelBins];
            for (int b = 0; b < MelBins; b++) frame[b] = melValues[f + b] / 10f + 2f;
            _mel.Add(frame);
        }
        if (_mel.Count > MaxMelFrames) _mel.RemoveRange(0, _mel.Count - MaxMelFrames);

        // 2) Speech embedding from the latest 76 mel frames.
        var window = new float[MelWindow * MelBins];
        for (int i = 0; i < MelWindow; i++) _mel[_mel.Count - MelWindow + i].CopyTo(window, i * MelBins);
        var embedding = Run(_embeddingModel, _embeddingInput, window, [1, MelWindow, MelBins, 1]);
        LastEmbedding = embedding.Length == EmbeddingSize ? embedding : embedding[..EmbeddingSize];
        _features.Add(LastEmbedding);
        if (_features.Count > MaxFeatures) _features.RemoveRange(0, _features.Count - MaxFeatures);

        // 3) Wake word classifier over the latest embeddings.
        if (_features.Count < _wakeFrames) return 0f;
        var input = new float[_wakeFrames * EmbeddingSize];
        for (int i = 0; i < _wakeFrames; i++) _features[_features.Count - _wakeFrames + i].CopyTo(input, i * EmbeddingSize);
        return Run(_wakeModel, _wakeInput, input, [1, _wakeFrames, EmbeddingSize])[0];
    }

    private static float[] Run(InferenceSession session, string inputName, float[] data, int[] shape)
    {
        var tensor = new DenseTensor<float>(data, shape);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        return results.First().AsTensor<float>().ToArray();
    }

    public void Dispose()
    {
        _melModel.Dispose();
        _embeddingModel.Dispose();
        _wakeModel.Dispose();
    }
}
