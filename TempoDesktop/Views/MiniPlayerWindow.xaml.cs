using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TempoDesktop.ViewModels;

namespace TempoDesktop.Views;

public partial class MiniPlayerWindow : Window
{
    private const double CompactHeight = 148;
    private const double ExpandedHeight = 264;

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

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        RootClipGrid.SizeChanged += OnRootSizeChanged;

        UpdateThumbnail();

        // Position in bottom right corner above taskbar
        var workingArea = SystemParameters.WorkArea;
        Left = workingArea.Right - Width - 24;
        Top = workingArea.Bottom - Height - 24;
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (RootClipGrid.ActualWidth > 0 && RootClipGrid.ActualHeight > 0)
        {
            RootClipGrid.Clip = new RectangleGeometry(
                new Rect(0, 0, RootClipGrid.ActualWidth, RootClipGrid.ActualHeight),
                18,
                18);
        }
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
                        ImgThumb.Source = bmp;
                        ImgBackdrop.Source = bmp;
                        ImgBackdrop.Visibility = Visibility.Visible;
                        return;
                    }
                }
                catch { }
            }

            ImgThumb.Source = null;
            ImgBackdrop.Source = null;
            ImgBackdrop.Visibility = Visibility.Collapsed;
        });
    }

    private void OnToggleLyricsClicked(object sender, RoutedEventArgs e)
    {
        _lyricsExpanded = !_lyricsExpanded;
        LyricsDrawer.Visibility = _lyricsExpanded ? Visibility.Visible : Visibility.Collapsed;
        _viewModel.SetLyricsDemand(_lyricsExpanded);

        if (_lyricsExpanded)
        {
            BtnLyricsToggle.SetResourceReference(BackgroundProperty, "TempoAccentContainerBrush");
            BtnLyricsToggle.SetResourceReference(ForegroundProperty, "TempoAccentBrush");
        }
        else
        {
            BtnLyricsToggle.ClearValue(BackgroundProperty);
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

    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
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
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        RootClipGrid.SizeChanged -= OnRootSizeChanged;
        if (_lyricsExpanded)
        {
            _viewModel.SetLyricsDemand(false);
        }
        base.OnClosed(e);
    }
}
