using System.Windows;
using TempoDesktop.Services;
using Wpf.Ui.Controls;

namespace TempoDesktop.Views;

public partial class PairingWindow : FluentWindow
{
    private readonly PairingService _pairingService;

    public PairingWindow(PairingService pairingService)
    {
        InitializeComponent();
        _pairingService = pairingService;
        _pairingService.PairingSucceeded += OnPairingSucceeded;

        LoadQr();
    }

    private void LoadQr()
    {
        _pairingService.PrepareForPairing();
        var bitmap = _pairingService.GenerateQrCodeBitmap();
        QrImage.Source = bitmap;

        var info = _pairingService.GetPairingInfo();
        TxtDesktopIp.Text = $"{info.DesktopIp}:{info.DesktopPort}";
        TxtTokenPreview.Text = info.Token.Length > 10 ? $"{info.Token[..10]}..." : info.Token;
    }

    private void OnPairingSucceeded(string deviceName)
    {
        Dispatcher.Invoke(() =>
        {
            TxtPairingStatus.Text = $"Successfully paired with {deviceName}!";
            TxtPairingStatus.Foreground = System.Windows.Media.Brushes.LightGreen;
            Task.Delay(1200).ContinueWith(_ => Dispatcher.Invoke(Close));
        });
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        _pairingService.StopPairingListener();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _pairingService.PairingSucceeded -= OnPairingSucceeded;
        _pairingService.StopPairingListener();
        base.OnClosed(e);
    }
}
