using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;

namespace TempoDesktop.Controls;

public partial class TempoSeekBar : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress),
        typeof(double),
        typeof(TempoSeekBar),
        new PropertyMetadata(0.0, OnVisualPropertyChanged));

    public static readonly DependencyProperty CanSeekProperty = DependencyProperty.Register(
        nameof(CanSeek),
        typeof(bool),
        typeof(TempoSeekBar),
        new PropertyMetadata(false, OnVisualPropertyChanged));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush),
        typeof(Brush),
        typeof(TempoSeekBar),
        new PropertyMetadata(Brushes.DimGray));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush),
        typeof(Brush),
        typeof(TempoSeekBar),
        new PropertyMetadata(Brushes.White));

    public static readonly DependencyProperty ThumbBrushProperty = DependencyProperty.Register(
        nameof(ThumbBrush),
        typeof(Brush),
        typeof(TempoSeekBar),
        new PropertyMetadata(Brushes.White));

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public bool CanSeek
    {
        get => (bool)GetValue(CanSeekProperty);
        set => SetValue(CanSeekProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush FillBrush
    {
        get => (Brush)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public Brush ThumbBrush
    {
        get => (Brush)GetValue(ThumbBrushProperty);
        set => SetValue(ThumbBrushProperty, value);
    }

    public event Action<double>? ScrubStarted;
    public event Action<double>? ScrubMoved;
    public event Action<double>? ScrubCommitted;
    public event Action? ScrubCancelled;

    private bool _isScrubbing;
    private bool _isHovered;
    private double _scrubPercent;

    public TempoSeekBar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateVisuals();
        Loaded += (_, _) => UpdateVisuals();
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TempoSeekBar bar)
            bar.UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        double width = HitArea.ActualWidth;
        double effectivePercent = Math.Clamp(_isScrubbing ? _scrubPercent : Progress, 0.0, 100.0);
        double fillWidth = width > 0 ? width * (effectivePercent / 100.0) : 0.0;

        FillBar.Width = fillWidth;

        bool interactive = CanSeek;
        HitArea.Cursor = interactive ? Cursors.Hand : Cursors.Arrow;
        ThumbCap.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;

        double barHeight = interactive && (_isHovered || _isScrubbing) ? 5.0 : 3.5;
        TrackBg.Height = barHeight;
        TrackBg.CornerRadius = new CornerRadius(barHeight / 2.0);
        FillBar.Height = barHeight;
        FillBar.CornerRadius = new CornerRadius(barHeight / 2.0);

        if (interactive)
        {
            double thumbW = _isScrubbing ? 4.5 : (_isHovered ? 4.0 : 3.0);
            double thumbH = _isScrubbing ? 15.0 : (_isHovered ? 14.0 : 12.0);
            ThumbCap.Width = thumbW;
            ThumbCap.Height = thumbH;
            ThumbCap.CornerRadius = new CornerRadius(thumbW / 2.0);

            double x = Math.Clamp(fillWidth - (thumbW / 2.0), 0.0, Math.Max(0.0, width - thumbW));
            ThumbTranslate.X = x;
        }
    }

    private double ComputePercentFromMouse(System.Windows.Input.MouseEventArgs e)
    {
        double width = HitArea.ActualWidth;
        if (width <= 0) return 0.0;
        double x = e.GetPosition(HitArea).X;
        return Math.Clamp((x / width) * 100.0, 0.0, 100.0);
    }

    private void OnHitAreaMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovered = true;
        UpdateVisuals();
    }

    private void OnHitAreaMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovered = false;
        UpdateVisuals();
    }

    private void OnHitAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanSeek) return;

        e.Handled = true;
        _isScrubbing = true;
        _scrubPercent = ComputePercentFromMouse(e);
        HitArea.CaptureMouse();
        UpdateVisuals();
        ScrubStarted?.Invoke(_scrubPercent);
    }

    private void OnHitAreaMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isScrubbing || !HitArea.IsMouseCaptured) return;

        e.Handled = true;
        _scrubPercent = ComputePercentFromMouse(e);
        UpdateVisuals();
        ScrubMoved?.Invoke(_scrubPercent);
    }

    private void OnHitAreaMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isScrubbing) return;

        e.Handled = true;
        double finalPercent = ComputePercentFromMouse(e);
        _scrubPercent = finalPercent;
        _isScrubbing = false;

        if (HitArea.IsMouseCaptured)
            HitArea.ReleaseMouseCapture();

        UpdateVisuals();
        ScrubCommitted?.Invoke(finalPercent);
    }

    private void OnHitAreaLostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isScrubbing) return;

        _isScrubbing = false;
        UpdateVisuals();
        ScrubCancelled?.Invoke();
    }
}
