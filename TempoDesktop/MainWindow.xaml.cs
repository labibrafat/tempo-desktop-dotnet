using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using TempoDesktop.Helpers;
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
    private readonly MediaListenerService _mediaListener;
    private readonly PhoneDiscoveryService _discoveryService;
    private readonly SyncClientService _syncClient;
    private readonly PairingService _pairingService;
    private readonly DiscordRpcService _discordRpc;
    private readonly LyricsService _lyricsService;
    private readonly TelemetryService _telemetryService;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly MainViewModel _viewModel;

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private MiniPlayerWindow? _miniPlayer;
    private HotkeyManager? _hotkeyManager;
    private System.Threading.Timer? _backgroundSyncTimer;
    private System.Threading.Timer? _batteryRefreshTimer;

    private string? _lastThumbnailData;
    private bool _servicesStarted;
    private bool _shownTrayBalloon;
    private volatile bool _isClosing;
    private int _batteryRefreshInFlight;

    public bool AllowClose { get; set; }

    public MainWindow()
    {
        InitializeComponent();

        // Initialize Services
        _configService = new ConfigService();
        ThemeService.ApplyTheme(_configService.Config.Theme, _configService.Config.Accent);
        _databaseService = new DatabaseService();
        _musicGuardService = new MusicGuardService();
        _discoveryService = new PhoneDiscoveryService();
        _syncClient = new SyncClientService(_configService, _databaseService, _discoveryService);
        _pairingService = new PairingService(_configService);
        _discordRpc = new DiscordRpcService(_configService);
        _lyricsService = new LyricsService();
        _telemetryService = new TelemetryService(_configService);

        _mediaListener = new MediaListenerService(
            _configService,
            _databaseService,
            _musicGuardService);

        _settingsViewModel = new SettingsViewModel(_configService, _mediaListener.SessionManager, _telemetryService);
        _settingsViewModel.SettingsChanged += OnSettingsChanged;

        _viewModel = new MainViewModel(
            _configService,
            _databaseService,
            _mediaListener,
            _syncClient,
            _pairingService,
            _discordRpc,
            _lyricsService,
            _settingsViewModel);

        DataContext = _viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        MainSeekBar.ScrubStarted += p => _viewModel.BeginScrub(p);
        MainSeekBar.ScrubMoved += p => _viewModel.UpdateScrub(p);
        MainSeekBar.ScrubCommitted += async p => await _viewModel.CommitScrubAsync(p);
        MainSeekBar.ScrubCancelled += () => _viewModel.CancelScrub();
    }

    private void OnSettingsChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            RegisterGlobalHotkeys();
            _mediaListener.RefreshActiveSession();
            _discordRpc.UpdatePresence(_viewModel.NowPlaying);
            UpdateSyncTimerPeriod();
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.NowPlaying))
        {
            UpdateMainThumbnail();
            UpdateTrayTooltip();
        }
        else if (e.PropertyName == nameof(MainViewModel.SyncStatus))
        {
            UpdateTrayTooltip();
        }
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        await StartBackgroundServicesAsync();
    }

    public async Task StartBackgroundServicesAsync()
    {
        if (_servicesStarted) return;
        _servicesStarted = true;

        try
        {
            SetupTrayIcon();

            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
                _hotkeyManager = new HotkeyManager(hwnd);
                RegisterGlobalHotkeys();
            }
            catch (Exception ex)
            {
                LogError("HotkeyManager", ex);
            }

            _telemetryService.TrackEvent("AppStart", new { paired = _configService.Config.IsPaired });

            try { await _mediaListener.StartAsync(); } catch (Exception ex) { LogError("MediaListener", ex); }
            try { _discordRpc.Initialize(); } catch (Exception ex) { LogError("DiscordRPC", ex); }

            // Background sync timer
            int syncMs = Math.Max(5000, _configService.GetSnapshot().SyncIntervalSeconds * 1000);
            _backgroundSyncTimer = new System.Threading.Timer(async _ =>
            {
                if (_isClosing) return;
                try
                {
                    if (_configService.GetSnapshot().IsPaired)
                    {
                        var (p, _, _) = _databaseService.GetQueueCounts();
                        if (p > 0 && !_isClosing)
                        {
                            await _syncClient.SyncBatchAsync(ignoreBackoff: false, bypassSettleWindow: false);
                            if (!_isClosing)
                            {
                                _ = Dispatcher.BeginInvoke(() => _viewModel.RefreshData());
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogError("SyncTimer", ex);
                }
            }, null, 5000, syncMs);

            // Periodic battery refresh every 2 minutes
            _batteryRefreshTimer = new System.Threading.Timer(async _ =>
            {
                if (_isClosing) return;
                if (Interlocked.Exchange(ref _batteryRefreshInFlight, 1) != 0) return;
                try
                {
                    if (_configService.GetSnapshot().IsPaired)
                    {
                        await _viewModel.RefreshBatteryAsync();
                    }
                }
                catch (Exception ex)
                {
                    LogError("BatteryTimer", ex);
                }
                finally
                {
                    Interlocked.Exchange(ref _batteryRefreshInFlight, 0);
                }
            }, null, 1500, 120_000);
        }
        catch (Exception ex)
        {
            LogError("StartBackgroundServices", ex);
        }
    }

    private void UpdateSyncTimerPeriod()
    {
        if (_backgroundSyncTimer == null) return;
        int syncMs = Math.Max(5000, _configService.Config.SyncIntervalSeconds * 1000);
        _backgroundSyncTimer.Change(syncMs, syncMs);
    }

    private static void LogError(string context, Exception ex) => App.LogCrash(context, ex);

    private void SetupTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon();
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "tempo_icon.ico");
        _trayIcon.Icon = File.Exists(iconPath)
            ? new System.Drawing.Icon(iconPath)
            : System.Drawing.SystemIcons.Application;

        _trayIcon.Text = "Tempo Desktop Sync";
        _trayIcon.Visible = true;

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open Dashboard", null, (s, e) => ShowWindow());
        menu.Items.Add("Settings...", null, (s, e) => OpenSettingsTab());
        menu.Items.Add("Mini Player", null, (s, e) => Dispatcher.BeginInvoke(LaunchMiniPlayer));
        menu.Items.Add("Sync Now", null, async (s, e) => await _viewModel.TriggerSyncAsync(ignoreBackoff: true, bypassSettleWindow: true));
        menu.Items.Add("-");
        menu.Items.Add("Exit", null, (s, e) =>
        {
            AllowClose = true;
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            Close();
            Application.Current.Shutdown();
        });

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (s, e) => ShowWindow();
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon == null) return;
        try
        {
            string text;
            var np = _viewModel.NowPlaying;
            if (np != null && !string.IsNullOrEmpty(np.Title))
            {
                text = $"Tempo: {np.Title} — {np.Artist}";
            }
            else
            {
                text = $"Tempo Desktop ({_viewModel.SyncStatus})";
            }

            // NotifyIcon.Text limit is 63 characters on Windows
            if (text.Length > 63)
                text = text[..60] + "...";

            _trayIcon.Text = text;
        }
        catch { }
    }

    private void CloseMiniPlayerIfOpen()
    {
        if (_miniPlayer != null)
        {
            var mp = _miniPlayer;
            _miniPlayer = null;
            if (mp.IsLoaded)
            {
                mp.Close();
            }
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (IsVisible)
        {
            CloseMiniPlayerIfOpen();
        }
    }

    public void ShowWindow()
    {
        Dispatcher.BeginInvoke(() =>
        {
            CloseMiniPlayerIfOpen();
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        });
    }

    private void OpenSettingsTab()
    {
        Dispatcher.BeginInvoke(() =>
        {
            ShowWindow();
            MainTabs.SelectedIndex = 4; // Settings tab
        });
    }

    private void OnMainTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, MainTabs))
        {
            bool onLyricsTab = MainTabs.SelectedIndex == 3;
            bool onSettingsTab = MainTabs.SelectedIndex == 4;
            _viewModel.SetLyricsDemand(onLyricsTab || (_miniPlayer?.IsLoaded == true));

            if (!onSettingsTab && _settingsViewModel.RecordingHotkeyTarget != null)
            {
                _settingsViewModel.CancelRecordingHotkey();
                RegisterGlobalHotkeys();
            }
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (AllowClose)
            return;

        // Minimize to system tray instead of exiting
        e.Cancel = true;
        Hide();

        if (!_shownTrayBalloon)
        {
            _shownTrayBalloon = true;
            _trayIcon?.ShowBalloonTip(1500, "Tempo Desktop Sync", "Still running in your system tray.", System.Windows.Forms.ToolTipIcon.Info);
        }
    }

    private void UpdateMainThumbnail()
    {
        Dispatcher.BeginInvoke(() =>
        {
            string? thumb = _viewModel.NowPlaying?.Thumbnail;
            if (string.Equals(thumb, _lastThumbnailData, StringComparison.Ordinal))
                return;

            _lastThumbnailData = thumb;

            if (!string.IsNullOrEmpty(thumb) && thumb.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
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
                        bmp.DecodePixelWidth = 288;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();
                        ImgMainThumbBrush.ImageSource = bmp;
                        MainArtFillBorder.Visibility = Visibility.Visible;
                        TxtMainArtFallback.Visibility = Visibility.Collapsed;
                        return;
                    }
                }
                catch { }
            }
            ImgMainThumbBrush.ImageSource = null;
            MainArtFillBorder.Visibility = Visibility.Collapsed;
            TxtMainArtFallback.Visibility = Visibility.Visible;
        });
    }

    private async void OnSyncNowClicked(object sender, RoutedEventArgs e) =>
        await _viewModel.TriggerSyncAsync(ignoreBackoff: true, bypassSettleWindow: true);

    private void OnPairPhoneClicked(object sender, RoutedEventArgs e)
    {
        var pairingWin = new PairingWindow(_pairingService) { Owner = this };
        pairingWin.ShowDialog();
        _viewModel.RefreshData();
        if (_configService.Config.IsPaired)
        {
            _ = _viewModel.TriggerSyncAsync(ignoreBackoff: true);
            _ = _viewModel.RefreshBatteryAsync();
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
            _viewModel.PhoneBattery = -1;
            _viewModel.SyncStatus = "Not paired";
            _viewModel.RefreshData();
        }
    }

    private void OnLaunchMiniPlayerClicked(object sender, RoutedEventArgs e) => LaunchMiniPlayer();

    private void LaunchMiniPlayer()
    {
        if (_miniPlayer == null || !_miniPlayer.IsLoaded)
        {
            _miniPlayer = new MiniPlayerWindow(_viewModel, () => ShowWindow());
            _miniPlayer.Closed += (s, e) => _miniPlayer = null;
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
    private void OnRefreshSessionsClicked(object sender, RoutedEventArgs e) => _settingsViewModel.RefreshAvailableSessions();

    private async void OnRetryFailedClicked(object sender, RoutedEventArgs e) => await _viewModel.RetryFailedPlaysAsync();

    private void OnDeletePlayClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement elem && elem.Tag is long id)
        {
            _viewModel.DeletePlay(id);
        }
    }

    private void OnClearHistoryClicked(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Are you sure you want to delete all recorded plays from the local database?",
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
            MessageBox.Show($"Successfully exported {count} plays to {dlg.FileName}", "Export CSV", MessageBoxButton.OK, MessageBoxImage.Information);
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
            MessageBox.Show($"Successfully exported {count} plays to {dlg.FileName}", "Export JSON", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnResetHotkeysClicked(object sender, RoutedEventArgs e)
    {
        _settingsViewModel.CancelRecordingHotkey();
        _settingsViewModel.ResetHotkeysToDefault();
    }

    private void OnSaveDesktopNameClicked(object sender, RoutedEventArgs e)
    {
        _settingsViewModel.SaveDesktopName();
        Keyboard.ClearFocus();
    }

    private void OnDesktopNameKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _settingsViewModel.SaveDesktopName();
            e.Handled = true;
            Keyboard.ClearFocus();
        }
    }

    private void OnRecordHotkeyClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement elem || elem.Tag is not string target)
            return;

        if (_settingsViewModel.RecordingHotkeyTarget == target)
        {
            _settingsViewModel.CancelRecordingHotkey();
            RegisterGlobalHotkeys();
            return;
        }

        _hotkeyManager?.UnregisterAll();
        _settingsViewModel.BeginRecordingHotkey(target);
    }

    private void OnClearHotkeyClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement elem || elem.Tag is not string target)
            return;

        _settingsViewModel.ApplyRecordedHotkey(target, "");
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_settingsViewModel.RecordingHotkeyTarget is not string target)
            return;

        e.Handled = true;
        Key actualKey = e.Key == Key.System ? e.SystemKey : e.Key;

        if (actualKey == Key.Escape)
        {
            _settingsViewModel.CancelRecordingHotkey();
            RegisterGlobalHotkeys();
            return;
        }

        if ((actualKey is Key.Back or Key.Delete) && Keyboard.Modifiers == ModifierKeys.None)
        {
            _settingsViewModel.ApplyRecordedHotkey(target, "");
            return;
        }

        if (HotkeyParser.TryFormatKeyGesture(Keyboard.Modifiers, actualKey, out string formatted))
        {
            _settingsViewModel.ApplyRecordedHotkey(target, formatted);
        }
    }

    private void OnThemeOptionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement elem && elem.Tag is string themeKey)
        {
            _settingsViewModel.Theme = themeKey;
        }
    }

    private void OnAccentOptionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement elem && elem.Tag is string accentKey)
        {
            _settingsViewModel.Accent = accentKey;
        }
    }

    private void OnOpenCrashLogClicked(object sender, RoutedEventArgs e) => OpenAppDataLog("crash.log", $"[Tempo Desktop Crash Log - Created {DateTime.Now}]\n");
    private void OnOpenTelemetryLogClicked(object sender, RoutedEventArgs e) => OpenAppDataLog("telemetry.jsonl", "# Tempo Desktop Telemetry Log\n");

    private static void OpenAppDataLog(string fileName, string header)
    {
        try
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(appData);
            string logPath = Path.Combine(appData, fileName);
            if (!File.Exists(logPath))
            {
                File.WriteAllText(logPath, header);
            }
            Process.Start(new ProcessStartInfo { FileName = logPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open {fileName}: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RegisterGlobalHotkeys()
    {
        if (_hotkeyManager == null) return;
        _hotkeyManager.UnregisterAll();

        string playPause = _configService.Config.PlayPauseHotkey;
        string next = _configService.Config.NextHotkey;
        string prev = _configService.Config.PreviousHotkey;

        HotkeyRegisterStatus playPauseStatus = _hotkeyManager.RegisterWithStatus(playPause, () =>
        {
            _ = _mediaListener.TryTogglePlayPauseAsync();
            _telemetryService.TrackHotkey("PlayPause");
        });

        HotkeyRegisterStatus nextStatus = _hotkeyManager.RegisterWithStatus(next, () =>
        {
            _ = _mediaListener.TrySkipNextAsync();
            _telemetryService.TrackHotkey("Next");
        });

        HotkeyRegisterStatus prevStatus = _hotkeyManager.RegisterWithStatus(prev, () =>
        {
            _ = _mediaListener.TrySkipPreviousAsync();
            _telemetryService.TrackHotkey("Previous");
        });

        _settingsViewModel.UpdateHotkeyRegistrationStatuses(playPauseStatus, nextStatus, prevStatus);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        _backgroundSyncTimer?.Dispose();
        _backgroundSyncTimer = null;
        _batteryRefreshTimer?.Dispose();
        _batteryRefreshTimer = null;

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _settingsViewModel.SettingsChanged -= OnSettingsChanged;
        _miniPlayer?.Close();
        _hotkeyManager?.Dispose();
        _telemetryService.Dispose();
        _trayIcon?.Dispose();
        _pairingService.Dispose();
        _mediaListener.Dispose();
        _syncClient.Dispose();
        _musicGuardService.Dispose();
        _lyricsService.Dispose();
        _discordRpc.Dispose();
        base.OnClosed(e);
    }
}
