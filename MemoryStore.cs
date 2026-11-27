using System.Text.Json;

namespace Jarvis;

/// <summary>Long-term facts about the user, saved to Documents\Jarvis\memory.json.</summary>
public sealed class MemoryStore
{
    private readonly string _path;
    private readonly List<string> _facts;
    private readonly object _lock = new();

    public MemoryStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "memory.json");
        try
        {
            _facts = File.Exists(_path) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_path)) ?? [] : [];
        }
        catch
        {
            _facts = [];
        }
    }

    public IReadOnlyList<string> Facts
    {
        get { lock (_lock) return _facts.ToList(); }
    }

    public void Add(string fact)
    {
        lock (_lock)
        {
            if (_facts.Contains(fact, StringComparer.OrdinalIgnoreCase)) return;
            _facts.Add(fact);
            Save();
        }
    }

    public int Remove(string keyword)
    {
        lock (_lock)
        {
            var removed = _facts.RemoveAll(f => f.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) Save();
            return removed;
        }
    }

    private void Save() =>
        File.WriteAllText(_path, JsonSerializer.Serialize(_facts, new JsonSerializerOptions { WriteIndented = true }));
}
