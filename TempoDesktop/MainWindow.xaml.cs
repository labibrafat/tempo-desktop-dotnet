using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using TempoDesktop.Services;
using TempoDesktop.ViewModels;
using TempoDesktop.Views;
using Wpf.Ui.Controls;

namespace TempoDesktop;

public partial class MainWindow : FluentWindow
{
    private readonly ConfigService _configService;
    private readonly DatabaseService _databaseService;
    private readonly MusicGuardService _musicGuardService;
    private readonly AudioRecognizerService _audioRecognizerService;
    private readonly MediaListenerService _mediaListener;
    private readonly PhoneDiscoveryService _discoveryService;
    private readonly SyncClientService _syncClient;
    private readonly PairingService _pairingService;
    private readonly PhoneWebSocketService _webSocketService;
    private readonly DiscordRpcService _discordRpc;
    private readonly LyricsService _lyricsService;
    private readonly TelemetryService _telemetryService;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly MainViewModel _viewModel;

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private MiniPlayerWindow? _miniPlayer;
    private SettingsWindow? _settingsWindow;
    private HotkeyManager? _hotkeyManager;
    private System.Threading.Timer? _backgroundSyncTimer;

    public MainWindow()
    {
        InitializeComponent();

        // Initialize Services
        _configService = new ConfigService();
        _databaseService = new DatabaseService();
        _musicGuardService = new MusicGuardService();
        _audioRecognizerService = new AudioRecognizerService();
        _discoveryService = new PhoneDiscoveryService();
        _syncClient = new SyncClientService(_configService, _databaseService, _discoveryService);
        _pairingService = new PairingService(_configService);
        _webSocketService = new PhoneWebSocketService(_configService);
        _discordRpc = new DiscordRpcService(_configService);
        _lyricsService = new LyricsService();
        _telemetryService = new TelemetryService(_configService);

        _mediaListener = new MediaListenerService(
            _configService,
            _databaseService,
            _musicGuardService,
            _audioRecognizerService);

        _settingsViewModel = new SettingsViewModel(_configService, _mediaListener.SessionManager, _telemetryService);
        _settingsViewModel.SettingsChanged += () =>
        {
            Dispatcher.Invoke(() =>
            {
                RegisterGlobalHotkeys();
                _mediaListener.RefreshActiveSession();
            });
        };

        // Initialize ViewModel
        _viewModel = new MainViewModel(
            _configService,
            _databaseService,
            _mediaListener,
            _syncClient,
            _pairingService,
            _webSocketService,
            _discordRpc,
            _lyricsService);

        DataContext = _viewModel;

        _viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.NowPlaying))
            {
                UpdateMainThumbnail();
            }
        };

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            SetupTrayIcon();

            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                _hotkeyManager = new HotkeyManager(hwnd);
                RegisterGlobalHotkeys();
            }
            catch (Exception ex)
            {
                LogError("HotkeyManager", ex);
            }

            _telemetryService.TrackEvent("AppStart", new { paired = _configService.Config.IsPaired });

            try { await _mediaListener.StartAsync(); } catch (Exception ex) { LogError("MediaListener", ex); }
            try { _webSocketService.Start(); } catch (Exception ex) { LogError("WebSocket", ex); }
            try { _discordRpc.Initialize(); } catch (Exception ex) { LogError("DiscordRPC", ex); }

            if (!_configService.Config.IsPaired)
            {
                try { _pairingService.StartPairingListener(); } catch (Exception ex) { LogError("PairingListener", ex); }
            }

            _backgroundSyncTimer = new System.Threading.Timer(async _ =>
            {
                try
                {
                    if (_configService.Config.IsPaired)
                    {
                        var (p, _, _) = _databaseService.GetQueueCounts();
                        if (p > 0)
                        {
                            await _syncClient.SyncBatchAsync();
                            Dispatcher.Invoke(() => _viewModel.RefreshData());
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogError("SyncTimer", ex);
                }
            }, null, 5000, Math.Max(5000, _configService.Config.SyncIntervalSeconds * 1000));

            if (_configService.Config.IsPaired)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        int bat = await _syncClient.GetBatteryInfoAsync();
                        Dispatcher.Invoke(() => _viewModel.PhoneBattery = bat);
                    }
                    catch (Exception ex)
                    {
                        LogError("BatteryProbe", ex);
                    }
                });
            }
        }
        catch (Exception ex)
        {
            LogError("OnWindowLoaded", ex);
        }
    }

    private static void LogError(string context, Exception ex)
    {
        try
        {
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(logDir);
            string logFile = Path.Combine(logDir, "crash.log");
            File.AppendAllText(logFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{context}] {ex}\n\n");
        }
        catch { }
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon();
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "tempo_icon.ico");
        if (File.Exists(iconPath))
        {
            _trayIcon.Icon = new System.Drawing.Icon(iconPath);
        }
        else
        {
            _trayIcon.Icon = System.Drawing.SystemIcons.Application;
        }

        _trayIcon.Text = "Tempo Desktop Sync";
        _trayIcon.Visible = true;

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open Dashboard", null, (s, e) => ShowWindow());
        menu.Items.Add("Settings...", null, (s, e) => Dispatcher.Invoke(LaunchSettings));
        menu.Items.Add("Mini Player", null, (s, e) => Dispatcher.Invoke(LaunchMiniPlayer));
        menu.Items.Add("Sync Now", null, async (s, e) => await _viewModel.TriggerSyncAsync());
        menu.Items.Add("-");
        menu.Items.Add("Exit", null, (s, e) =>
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            Application.Current.Shutdown();
        });

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (s, e) => ShowWindow();
    }

    private void ShowWindow()
    {
        Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Minimize to system tray instead of exiting
        e.Cancel = true;
        Hide();
        _trayIcon?.ShowBalloonTip(1500, "Tempo Desktop", "Running in background in system tray", System.Windows.Forms.ToolTipIcon.Info);
    }

    private void UpdateMainThumbnail()
    {
        Dispatcher.Invoke(() =>
        {
            string? thumb = _viewModel.NowPlaying?.Thumbnail;
            if (!string.IsNullOrEmpty(thumb) && thumb.StartsWith("data:image"))
            {
                try
                {
                    int commaIdx = thumb.IndexOf(',');
                    if (commaIdx >= 0)
                    {
                        byte[] bytes = Convert.FromBase64String(thumb[(commaIdx + 1)..]);
                        var bmp = new BitmapImage();
                        using var ms = new MemoryStream(bytes);
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();
                        ImgMainThumb.Source = bmp;
                        return;
                    }
                }
                catch { }
            }
            ImgMainThumb.Source = null;
        });
    }

    private async void OnSyncNowClicked(object sender, RoutedEventArgs e) => await _viewModel.TriggerSyncAsync();

    private void OnPairPhoneClicked(object sender, RoutedEventArgs e)
    {
        var pairingWin = new PairingWindow(_pairingService) { Owner = this };
        pairingWin.ShowDialog();
        _viewModel.RefreshData();
        if (_configService.Config.IsPaired)
        {
            _ = _viewModel.TriggerSyncAsync();
        }
    }

    private void OnUnpairClicked(object sender, RoutedEventArgs e)
    {
        var res = MessageBox.Show(
            "Are you sure you want to disconnect and unpair this phone?",
            "Unpair Phone",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Yes)
        {
            _pairingService.StopPairingListener();
            _configService.Update(c =>
            {
                c.Paired = false;
                c.PhoneIp = "";
                c.AuthToken = "";
                c.PhoneDeviceName = "";
            });
            _viewModel.RefreshData();
            _pairingService.StartPairingListener();
        }
    }

    private void OnLaunchMiniPlayerClicked(object sender, RoutedEventArgs e)
    {
        LaunchMiniPlayer();
    }

    private void LaunchMiniPlayer()
    {
        if (_miniPlayer == null || !_miniPlayer.IsLoaded)
        {
            _miniPlayer = new MiniPlayerWindow(_viewModel, () => ShowWindow());
            _miniPlayer.Show();
            Hide();
        }
        else
        {
            _miniPlayer.Activate();
        }
    }

    private async void OnPlayPauseClicked(object sender, RoutedEventArgs e) => await _viewModel.PlayPauseAsync();
    private async void OnNextClicked(object sender, RoutedEventArgs e) => await _viewModel.NextTrackAsync();
    private async void OnPrevClicked(object sender, RoutedEventArgs e) => await _viewModel.PreviousTrackAsync();

    private void OnRefreshClicked(object sender, RoutedEventArgs e) => _viewModel.RefreshData();

    private void OnDeletePlayClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement elem && elem.Tag is long id)
        {
            _viewModel.DeletePlay(id);
        }
    }

    private void OnClearHistoryClicked(object sender, RoutedEventArgs e)
    {
        var result = System.Windows.MessageBox.Show(
            "Are you sure you want to delete all recorded plays from local database?",
            "Clear History",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Yes)
        {
            _viewModel.ClearHistory();
        }
    }

    private void OnExportCsvClicked(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            FileName = $"tempo_export_{DateTime.Now:yyyyMMdd}.csv",
            DefaultExt = ".csv",
            Filter = "CSV documents (.csv)|*.csv"
        };

        if (dlg.ShowDialog() == true)
        {
            int count = _viewModel.ExportCsv(dlg.FileName);
            System.Windows.MessageBox.Show($"Successfully exported {count} plays to {dlg.FileName}", "Export CSV", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnExportJsonClicked(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            FileName = $"tempo_export_{DateTime.Now:yyyyMMdd}.json",
            DefaultExt = ".json",
            Filter = "JSON documents (.json)|*.json"
        };

        if (dlg.ShowDialog() == true)
        {
            int count = _viewModel.ExportJson(dlg.FileName);
            System.Windows.MessageBox.Show($"Successfully exported {count} plays to {dlg.FileName}", "Export JSON", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        _viewModel.SaveConfig();
        RegisterGlobalHotkeys();
        _mediaListener.RefreshActiveSession();
    }

    private void OnOpenSettingsWindowClicked(object sender, RoutedEventArgs e)
    {
        LaunchSettings();
    }

    private void OnPreferredSessionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        _viewModel.SaveConfig();
        _mediaListener.RefreshActiveSession();
    }

    private void LaunchSettings()
    {
        if (_settingsWindow == null || !_settingsWindow.IsLoaded)
        {
            _settingsViewModel.RefreshAvailableSessions();
            _settingsWindow = new SettingsWindow(_settingsViewModel);
            _settingsWindow.Owner = this;
            _settingsWindow.Closed += (s, e) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        else
        {
            _settingsWindow.Activate();
        }
    }

    private void RegisterGlobalHotkeys()
    {
        if (_hotkeyManager == null) return;
        _hotkeyManager.UnregisterAll();

        string playPause = _configService.Config.PlayPauseHotkey;
        string next = _configService.Config.NextHotkey;
        string prev = _configService.Config.PreviousHotkey;

        if (!string.IsNullOrWhiteSpace(playPause))
        {
            _hotkeyManager.Register(playPause, () =>
            {
                _ = _mediaListener.TryTogglePlayPauseAsync();
                _telemetryService.TrackHotkey("PlayPause");
            });
        }

        if (!string.IsNullOrWhiteSpace(next))
        {
            _hotkeyManager.Register(next, () =>
            {
                _ = _mediaListener.TrySkipNextAsync();
                _telemetryService.TrackHotkey("Next");
            });
        }

        if (!string.IsNullOrWhiteSpace(prev))
        {
            _hotkeyManager.Register(prev, () =>
            {
                _ = _mediaListener.TrySkipPreviousAsync();
                _telemetryService.TrackHotkey("Previous");
            });
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _hotkeyManager?.Dispose();
        _telemetryService?.Dispose();
        _trayIcon?.Dispose();
        _backgroundSyncTimer?.Dispose();
        _mediaListener.Dispose();
        _webSocketService.Dispose();
        _discordRpc.Dispose();
        _audioRecognizerService.Dispose();
        base.OnClosed(e);
    }
}
