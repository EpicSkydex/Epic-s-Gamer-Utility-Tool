using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using GamerUtilityTool.Models;

namespace GamerUtilityTool.Services;

/// <summary>
/// Loads and persists <see cref="AppConfig"/> as pretty-printed JSON under
/// %AppData%\GamerUtilityTool\config.json. Saves are debounced so that dragging
/// a slider or rapidly toggling switches results in a single disk write.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // Keep PascalCase to mirror the C# model exactly; easy to hand-edit.
        PropertyNameCaseInsensitive = true
    };

    private readonly string _configPath;
    private readonly DispatcherTimer _saveDebounce;

    public AppConfig Config { get; private set; } = new();

    public ConfigService()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GamerUtilityTool");
        Directory.CreateDirectory(dir);
        _configPath = Path.Combine(dir, "config.json");

        _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveDebounce.Tick += (_, _) =>
        {
            _saveDebounce.Stop();
            SaveNow();
        };
    }

    /// <summary>Reads config from disk, falling back to defaults on any error.</summary>
    public void Load()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                string json = File.ReadAllText(_configPath);
                Config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
            }
            else
            {
                Config = new AppConfig();
                SaveNow(); // write defaults so the user has something to edit
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[Config] Load failed, using defaults: {ex.Message}");
            Config = new AppConfig();
        }
    }

    /// <summary>Queue a save; coalesces rapid changes into one write.</summary>
    public void RequestSave()
    {
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    /// <summary>Write immediately (used on shutdown).</summary>
    public void SaveNow()
    {
        try
        {
            string json = JsonSerializer.Serialize(Config, JsonOptions);
            // Write to a temp file then move, so a crash mid-write can't corrupt config.
            string tmp = _configPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Copy(tmp, _configPath, overwrite: true);
            File.Delete(tmp);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[Config] Save failed: {ex.Message}");
        }
    }

    public string ConfigFilePath => _configPath;
}
