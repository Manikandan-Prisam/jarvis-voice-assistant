using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jarvis;

/// <summary>Settings loaded from jarvis.json (next to the exe). Edit D:\Jarvis\jarvis.json and rebuild/run.</summary>
public sealed class Config
{
    public string OllamaUrl { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "llama3.2";
    public string UserName { get; set; } = "";
    public string UserTitle { get; set; } = "sir";
    public string VoiceName { get; set; } = "David";
    public int SpeechRate { get; set; } = 1;
    public float WakeWordConfidence { get; set; } = 0.75f;
    public string WhisperModel { get; set; } = "base.en";
    public int MinSpeechLevel { get; set; } = 400;
    public int FollowUpSeconds { get; set; } = 6;
    public bool ConfirmPowerShell { get; set; } = true;
    public string NewsRegion { get; set; } = "IN";

    [JsonIgnore]
    public string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Jarvis");

    public static Config Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "jarvis.json");
        Config cfg = new();
        if (File.Exists(path))
        {
            try
            {
                cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip }) ?? new();
            }
            catch (Exception ex)
            {
                Ui.Error($"Could not read jarvis.json ({ex.Message}). Using defaults.");
            }
        }
        Directory.CreateDirectory(cfg.DataDir);
        return cfg;
    }
}
