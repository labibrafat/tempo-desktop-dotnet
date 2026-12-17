using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using TempoDesktop.ViewModels;

namespace TempoDesktop.Views;

public partial class MiniPlayerWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly Action _onRestoreRequested;

    public MiniPlayerWindow(MainViewModel viewModel, Action onRestoreRequested)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _onRestoreRequested = onRestoreRequested;
        DataContext = _viewModel;

        _viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.NowPlaying))
            {
                UpdateThumbnail();
            }
        };

        UpdateThumbnail();

        // Position in bottom right corner above taskbar
        var workingArea = SystemParameters.WorkArea;
        Left = workingArea.Right - Width - 24;
        Top = workingArea.Bottom - Height - 24;
    }

    private void UpdateThumbnail()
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
                        ImgThumb.Source = bmp;
                        return;
                    }
                }
                catch { }
            }
            ImgThumb.Source = null;
        });
    }

    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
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
}
