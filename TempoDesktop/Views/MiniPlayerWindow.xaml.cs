using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TempoDesktop.Controls;
using TempoDesktop.Helpers;
using TempoDesktop.ViewModels;
using Color = System.Windows.Media.Color;

namespace TempoDesktop.Views;

public partial class MiniPlayerWindow : Window
{
    private const double CompactHeight = 142;
    private const double ExpandedHeight = 256;

    private readonly MainViewModel _viewModel;
    private readonly Action _onRestoreRequested;
    private string? _lastThumbnailData;
    private bool _lyricsExpanded;
    private bool _shiftedUpOnExpand;

    public MiniPlayerWindow(MainViewModel viewModel, Action onRestoreRequested)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _onRestoreRequested = onRestoreRequested;
        DataContext = _viewModel;

        ApplyAdaptivePalette(null);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        MiniSeekBar.ScrubStarted += p => _viewModel.BeginScrub(p);
        MiniSeekBar.ScrubMoved += p => _viewModel.UpdateScrub(p);
        MiniSeekBar.ScrubCommitted += async p => await _viewModel.CommitScrubAsync(p);
        MiniSeekBar.ScrubCancelled += () => _viewModel.CancelScrub();
        UpdateThumbnail();

        // Position in bottom right corner above taskbar
        var workingArea = SystemParameters.WorkArea;
        Left = workingArea.Right - Width - 24;
        Top = workingArea.Bottom - Height - 24;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.NowPlaying))
        {
            UpdateThumbnail();
        }
    }

    private void UpdateThumbnail()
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
                        bmp.DecodePixelWidth = 152;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();

                        ImgThumbBrush.ImageSource = bmp;
                        ArtFillBorder.Visibility = Visibility.Visible;
                        TxtArtFallback.Visibility = Visibility.Collapsed;

                        var palette = ArtworkColorExtractor.ExtractFromBitmap(bmp);
                        ApplyAdaptivePalette(palette);
                        return;
                    }
                }
                catch { }
            }

            ImgThumbBrush.ImageSource = null;
            ArtFillBorder.Visibility = Visibility.Collapsed;
            TxtArtFallback.Visibility = Visibility.Visible;
            ApplyAdaptivePalette(null);
        });
    }

    private void ApplyAdaptivePalette(ArtworkMiniPalette? palette)
    {
        if (palette == null)
        {
            Resources["MiniSurfaceBrush"] = FindResource("TempoMiniPlayerBgBrush");
            Resources["MiniBorderBrush"] = FindResource("TempoHairlineStrongBrush");
            Resources["MiniSecondaryBtnBrush"] = FindResource("TempoSurface2Brush");
            Resources["MiniSecondaryBtnHoverBrush"] = FindResource("TempoSurface3Brush");
            Resources["MiniAccentBrush"] = FindResource("TempoAccentBrush");
            Resources["MiniOnAccentBrush"] = FindResource("TempoOnAccentBrush");
            Resources["MiniTrackBrush"] = FindResource("TempoSurface3Brush");
            return;
        }

        SetFrozenBrush("MiniSurfaceBrush", palette.SurfaceBg);
        SetFrozenBrush("MiniBorderBrush", palette.BorderTint);
        SetFrozenBrush("MiniSecondaryBtnBrush", palette.SecondaryButtonBg);
        SetFrozenBrush("MiniSecondaryBtnHoverBrush", palette.SecondaryButtonHoverBg);
        SetFrozenBrush("MiniAccentBrush", palette.Accent);
        SetFrozenBrush("MiniOnAccentBrush", palette.OnAccent);
        SetFrozenBrush("MiniTrackBrush", palette.TrackBg);
    }

    private void SetFrozenBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    private void OnToggleLyricsClicked(object sender, RoutedEventArgs e)
    {
        _lyricsExpanded = !_lyricsExpanded;
        LyricsDrawer.Visibility = _lyricsExpanded ? Visibility.Visible : Visibility.Collapsed;
        _viewModel.SetLyricsDemand(_lyricsExpanded);

        if (_lyricsExpanded)
        {
            BtnLyricsToggle.SetResourceReference(ForegroundProperty, "MiniAccentBrush");
        }
        else
        {
            BtnLyricsToggle.ClearValue(ForegroundProperty);
        }

        var workArea = SystemParameters.WorkArea;
        double delta = ExpandedHeight - CompactHeight;

        if (_lyricsExpanded)
        {
            if (Top + ExpandedHeight > workArea.Bottom - 12)
            {
                _shiftedUpOnExpand = true;
                Top = Math.Max(workArea.Top + 12, workArea.Bottom - ExpandedHeight - 16);
            }
            Height = ExpandedHeight;
        }
        else
        {
            Height = CompactHeight;
            if (_shiftedUpOnExpand)
            {
                Top = Math.Min(workArea.Bottom - CompactHeight - 16, Top + delta);
                _shiftedUpOnExpand = false;
            }
        }
    }

    private static bool IsInteractiveControl(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase or TempoSeekBar)
                return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (IsInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        if (e.ClickCount == 2)
        {
            _onRestoreRequested();
            Close();
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private async void OnPlayPauseClicked(object sender, RoutedEventArgs e) => await _viewModel.PlayPauseAsync();
    private async void OnNextClicked(object sender, RoutedEventArgs e) => await _viewModel.NextTrackAsync();
    private async void OnPrevClicked(object sender, RoutedEventArgs e) => await _viewModel.PreviousTrackAsync();

    private void OnRestoreClicked(object sender, RoutedEventArgs e)
    {
        _onRestoreRequested();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.CancelScrub();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        if (_lyricsExpanded)
        {
            _viewModel.SetLyricsDemand(false);
        }
        base.OnClosed(e);
    }
}
