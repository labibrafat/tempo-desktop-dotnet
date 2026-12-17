using System.IO;
using System.Text.Json;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class ConfigService
{
    private readonly string _configPath;
    private AppConfig _config;

    public event Action<AppConfig>? ConfigChanged;

    public ConfigService(string? customPath = null)
    {
        if (!string.IsNullOrEmpty(customPath))
        {
            _configPath = customPath;
        }
        else
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(appData);
            _configPath = Path.Combine(appData, "config.json");
        }

        _config = LoadConfig();
    }

    public AppConfig Config => _config;

    public AppConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                string json = File.ReadAllText(_configPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg != null)
                {
                    _config = cfg;
                    return _config;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Config] Error loading config: {ex.Message}");
        }

        _config = new AppConfig();
        return _config;
    }

    public void SaveConfig()
    {
        try
        {
            string json = JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_configPath, json);
            ConfigChanged?.Invoke(_config);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Config] Error saving config: {ex.Message}");
        }
    }

    public void Update(Action<AppConfig> updateAction)
    {
        updateAction(_config);
        SaveConfig();
    }
}
