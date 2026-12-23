using System.Text.Json;

namespace JarvisMobile.Core;

/// <summary>Long-term facts about the user ("remember that my birthday is 5 May").</summary>
public sealed class MemoryStore
{
    private readonly List<string> _facts;

    public MemoryStore()
    {
        try { _facts = JsonSerializer.Deserialize<List<string>>(Preferences.Default.Get("memory", "[]")) ?? []; }
        catch { _facts = []; }
    }

    public IReadOnlyList<string> Facts => _facts;

    public void Add(string fact)
    {
        if (string.IsNullOrWhiteSpace(fact) || _facts.Contains(fact, StringComparer.OrdinalIgnoreCase)) return;
        _facts.Add(fact.Trim());
        Save();
    }

    public int Remove(string keyword)
    {
        var n = _facts.RemoveAll(f => f.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        if (n > 0) Save();
        return n;
    }

    private void Save() => Preferences.Default.Set("memory", JsonSerializer.Serialize(_facts));
}
