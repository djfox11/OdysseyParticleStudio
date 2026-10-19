using System.Text.Json;
using System.Text.Json.Serialization;

namespace OdysseyParticleStudio;

/// <summary>User settings, stored as JSON in %APPDATA%\OdysseyParticleStudio\config.json.</summary>
public sealed class AppConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string? RomFsPath { get; set; }
    public float UiScale { get; set; } = 1.0f;
    public float BrowserWidth { get; set; } = 340;
    public float InspectorWidth { get; set; } = 430;
    public bool ShowAnnotatedShaders { get; set; } = true;
    public bool PrecompileShaders { get; set; } = true;
    public int WindowWidth { get; set; } = 1600;
    public int WindowHeight { get; set; } = 960;

    [JsonIgnore]
    public static string ConfigDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OdysseyParticleStudio");

    [JsonIgnore]
    private static string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), JsonOptions) ?? new AppConfig();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Ignoring unreadable config: {ex.Message}");
        }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not save config: {ex.Message}");
        }
    }
}
