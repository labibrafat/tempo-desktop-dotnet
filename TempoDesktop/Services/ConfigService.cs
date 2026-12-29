using System.IO;
using System.Text.Json;
using TempoDesktop.Helpers;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class ConfigService
{
    private readonly string _configPath;
    private readonly object _lock = new();
    private AppConfig _config = new();

    public event Action<AppConfig>? ConfigChanged;

    public ConfigService(string? customPath = null)
    {
        if (!string.IsNullOrEmpty(customPath))
        {
            _configPath = customPath;
            string? dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
        }
        else
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(appData);
            _configPath = Path.Combine(appData, "config.json");
        }

        _config = LoadConfig();
    }

    public AppConfig Config
    {
        get
        {
            lock (_lock)
            {
                return _config;
            }
        }
    }

    public AppConfig GetSnapshot()
    {
        lock (_lock)
        {
            return CloneConfig(_config);
        }
    }

    public AppConfig LoadConfig()
    {
        bool needsMigrationSave = false;
        AppConfig loaded;

        lock (_lock)
        {
            loaded = new AppConfig();
            try
            {
                if (File.Exists(_configPath))
                {
                    string json = File.ReadAllText(_configPath);
                    var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                    if (cfg != null)
                    {
                        if (!string.IsNullOrEmpty(cfg.AuthToken))
                        {
                            if (TokenProtector.IsProtected(cfg.AuthToken))
                            {
                                try
                                {
                                    cfg.AuthToken = TokenProtector.Unprotect(cfg.AuthToken);
                                }
                                catch (Exception ex)
                                {
                                    Console.WriteLine($"[Config] Failed to decrypt stored auth token: {ex.Message}");
                                    cfg.AuthToken = "";
                                    cfg.Paired = false;
                                }
                            }
                            else
                            {
                                // Legacy plaintext token on disk — migrate to DPAPI immediately
                                needsMigrationSave = true;
                            }
                        }

                        if (string.IsNullOrWhiteSpace(cfg.Theme) || cfg.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase))
                        {
                            cfg.Theme = "Obsidian";
                        }

                        if (string.IsNullOrWhiteSpace(cfg.Accent))
                        {
                            cfg.Accent = "Silver";
                        }

                        loaded = cfg;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Config] Error loading config: {ex.Message}");
            }

            _config = loaded;
        }

        if (needsMigrationSave)
        {
            SaveConfig();
        }

        return loaded;
    }

    public void SaveConfig()
    {
        AppConfig snapshot;
        string tmpPath = _configPath + ".tmp";
        lock (_lock)
        {
            snapshot = CloneConfig(_config);
            try
            {
                var diskCopy = CloneConfig(snapshot);
                if (!string.IsNullOrEmpty(diskCopy.AuthToken))
                {
                    diskCopy.AuthToken = TokenProtector.Protect(diskCopy.AuthToken);
                }

                string json = JsonSerializer.Serialize(diskCopy, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(tmpPath, json);

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        File.Move(tmpPath, _configPath, overwrite: true);
                        break;
                    }
                    catch (IOException) when (attempt < 2)
                    {
                        Thread.Sleep(50 * (attempt + 1));
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Config] Error saving config: {ex.Message}");
                try
                {
                    if (File.Exists(tmpPath))
                        File.Delete(tmpPath);
                }
                catch { }
            }
        }

        ConfigChanged?.Invoke(snapshot);
    }

    public void Update(Action<AppConfig> updateAction)
    {
        lock (_lock)
        {
            updateAction(_config);
        }
        SaveConfig();
    }

    private static AppConfig CloneConfig(AppConfig src)
    {
        return new AppConfig
        {
            Paired = src.Paired,
            PhoneIp = src.PhoneIp,
            PhonePort = src.PhonePort,
            AuthToken = src.AuthToken,
            PhoneDeviceName = src.PhoneDeviceName,
            DesktopName = src.DesktopName,
            MinListenSeconds = src.MinListenSeconds,
            MinCompletionPercent = src.MinCompletionPercent,
            SyncIntervalSeconds = src.SyncIntervalSeconds,
            AutoDiscover = src.AutoDiscover,
            Autostart = src.Autostart,
            TrackBrowsers = src.TrackBrowsers,
            StrictMusicShield = src.StrictMusicShield,
            DiscordRpcEnabled = src.DiscordRpcEnabled,
            PlayPauseHotkey = src.PlayPauseHotkey,
            NextHotkey = src.NextHotkey,
            PreviousHotkey = src.PreviousHotkey,
            TelemetryEnabled = src.TelemetryEnabled,
            PreferredSession = src.PreferredSession,
            Theme = src.Theme,
            Accent = src.Accent
        };
    }
}
