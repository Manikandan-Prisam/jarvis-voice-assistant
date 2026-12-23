using System.Text.Json;

namespace JarvisMobile.Voice;

/// <summary>
/// Personal wake word: the user says "Jarvis" a few times in Settings, and we keep the speech-embedding sequence of
/// each recording (the same 96-value embeddings the detector already computes every 80 ms). While listening, the
/// latest embeddings are compared with those recordings using DTW + cosine distance. This works for any accent,
/// because it matches the user's own voice instead of a model trained on other people saying "Hey Jarvis".
/// </summary>
public sealed class WakeTemplates
{
    private const int LiveMax = 40;                // 3.2 s of embeddings
    private readonly List<float[]> _live = [];

    public List<float[][]> Templates { get; private set; } = [];

    /// <summary>Match if the DTW distance is at or below this (0 = identical, 1 = unrelated).</summary>
    public float Threshold { get; set; } = 0.2f;

    public bool IsTrained => Templates.Count > 0;

    // ---------------- enrollment ----------------

    /// <summary>Embedding sequence of the spoken word inside a recording, or null if no speech was found.</summary>
    public static float[][]? Extract(WakeWordDetector detector, short[] pcm)
    {
        detector.Reset();
        var embeddings = new List<float[]>();
        var loudness = new List<double>();
        var chunk = WakeWordDetector.ChunkSamples;
        for (int i = 0; i + chunk <= pcm.Length; i += chunk)
        {
            var span = pcm.AsSpan(i, chunk);
            detector.Process(span);
            embeddings.Add((float[])detector.LastEmbedding!.Clone());
            double sum = 0;
            foreach (var s in span) sum += s * (double)s;
            loudness.Add(Math.Sqrt(sum / chunk));
        }
        if (embeddings.Count < 8) return null;

        var noise = loudness.Order().ElementAt(loudness.Count / 10);
        var threshold = Math.Max(noise * 3, 250);
        var first = loudness.FindIndex(r => r > threshold);
        var last = loudness.FindLastIndex(r => r > threshold);
        if (first < 0 || last - first > 25) return null;   // nothing said, or far too long for one word

        // Each embedding describes the previous ~0.76 s, so keep a few chunks after the word ends.
        var end = Math.Min(embeddings.Count - 1, last + 4);
        return embeddings.GetRange(first, end - first + 1).ToArray();
    }

    /// <summary>Sets the match threshold from how similar the user's own recordings are to each other.</summary>
    public void Calibrate()
    {
        var worst = 0f;
        for (int i = 0; i < Templates.Count; i++)
            for (int j = 0; j < Templates.Count; j++)
                if (i != j) worst = Math.Max(worst, Distance(Templates[i], Templates[j]));
        Threshold = Templates.Count < 2 ? 0.2f : Math.Clamp(worst * 1.15f, 0.08f, 0.3f);
    }

    // ---------------- live detection ----------------

    public void Reset() => _live.Clear();

    /// <summary>Feed the newest embedding; returns the best (lowest) distance to any recording.</summary>
    public float Push(float[] embedding)
    {
        _live.Add((float[])embedding.Clone());
        if (_live.Count > LiveMax) _live.RemoveAt(0);
        if (!IsTrained) return 1f;
        var best = 1f;
        foreach (var t in Templates)
            if (_live.Count >= t.Length / 2) best = Math.Min(best, Distance(t, _live));
        return best;
    }

    /// <summary>
    /// Subsequence DTW: the whole template must align with a stretch of <paramref name="live"/> that ends at its
    /// newest element. Average cosine distance along the path.
    /// </summary>
    private static float Distance(float[][] template, IReadOnlyList<float[]> live)
    {
        int m = template.Length;
        int n = Math.Min(live.Count, m * 2);
        int offset = live.Count - n;
        var cost = new float[m, n];
        var len = new int[m, n];
        for (int i = 0; i < m; i++)
            for (int j = 0; j < n; j++)
            {
                var c = CosineDistance(template[i], live[offset + j]);
                if (i == 0) { cost[i, j] = c; len[i, j] = 1; continue; }   // free start anywhere in the live window
                float best = cost[i - 1, j]; int bl = len[i - 1, j];
                if (j > 0 && cost[i - 1, j - 1] / len[i - 1, j - 1] <= best / bl) { best = cost[i - 1, j - 1]; bl = len[i - 1, j - 1]; }
                if (j > 0 && cost[i, j - 1] / len[i, j - 1] < best / bl) { best = cost[i, j - 1]; bl = len[i, j - 1]; }
                cost[i, j] = best + c;
                len[i, j] = bl + 1;
            }
        return cost[m - 1, n - 1] / len[m - 1, n - 1];
    }

    private static float CosineDistance(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 1f : (float)(1 - dot / Math.Sqrt(na * nb));
    }

    // ---------------- storage ----------------

    private sealed record Stored(List<float[][]> Templates, float Threshold);

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(new Stored(Templates, Threshold)));

    public static WakeTemplates Load(string path)
    {
        var t = new WakeTemplates();
        try
        {
            if (!File.Exists(path)) return t;
            var s = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path));
            if (s is not null) { t.Templates = s.Templates; t.Threshold = s.Threshold; }
        }
        catch { /* corrupt file = untrained */ }
        return t;
    }
}
