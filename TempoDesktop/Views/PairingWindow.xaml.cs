using System.Windows;
using System.Windows.Media;
using TempoDesktop.Services;
using Wpf.Ui.Controls;

namespace TempoDesktop.Views;

public partial class PairingWindow : FluentWindow
{
    private readonly PairingService _pairingService;
    private bool _useLegacyV2;
    private bool _closing;

    public PairingWindow(PairingService pairingService)
    {
        InitializeComponent();
        _pairingService = pairingService;
        _pairingService.PairingSucceeded += OnPairingSucceeded;

        LoadQr(useLegacyV2: false);
    }

    private void LoadQr(bool useLegacyV2)
    {
        _useLegacyV2 = useLegacyV2;
        _pairingService.PrepareForPairing(useLegacyV2);

        QrImage.Source = _pairingService.GenerateQrCodeBitmap();

        var info = _pairingService.GetPairingInfo();
        TxtDesktopIp.Text = $"{info.DesktopIp}:{info.DesktopPort}";
        TxtTokenPreview.Text = info.Token.Length > 10 ? $"{info.Token[..10]}..." : info.Token;

        if (useLegacyV2)
        {
            SecurityBadge.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x20, 0xFF, 0xB3, 0x7A));
            SecurityBadge.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x47, 0xFF, 0xB3, 0x7A));
            TxtSecurityMode.Text = "Compatibility Mode (v2 • Active Probe)";
            TxtSecurityMode.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB3, 0x7A));
            BtnToggleMode.Content = "Switch back to ECDH Encrypted QR (v3)";
            TxtPairingStatus.Text = "Waiting for phone (callback + LAN probe)...";
        }
        else
        {
            SecurityBadge.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x20, 0x8F, 0xCB, 0x9B));
            SecurityBadge.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x47, 0x8F, 0xCB, 0x9B));
            TxtSecurityMode.Text = "ECDH Encrypted (v3)";
            TxtSecurityMode.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8F, 0xCB, 0x9B));
            BtnToggleMode.Content = "Firewall blocking? Switch to Compatibility QR (v2)";
            TxtPairingStatus.Text = "Waiting for phone to scan...";
        }
    }

    private void OnPairingSucceeded(string deviceName)
    {
        Dispatcher.Invoke(() =>
        {
            SpinnerRing.Visibility = Visibility.Collapsed;
            TxtPairingStatus.Text = $"Successfully paired with {deviceName}!";
            TxtPairingStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8F, 0xCB, 0x9B));

            _ = Task.Run(async () =>
            {
                await Task.Delay(1100);
                Dispatcher.Invoke(() =>
                {
                    if (!_closing && IsLoaded)
                    {
                        Close();
                    }
                });
            });
        });
    }

    private void OnRefreshQrClicked(object sender, RoutedEventArgs e)
    {
        LoadQr(_useLegacyV2);
    }

    private void OnToggleModeClicked(object sender, RoutedEventArgs e)
    {
        LoadQr(!_useLegacyV2);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _pairingService.PairingSucceeded -= OnPairingSucceeded;
        _pairingService.StopPairingListener();
        base.OnClosed(e);
    }
}
