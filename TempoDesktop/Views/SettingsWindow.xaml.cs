using System.Diagnostics;
using System.IO;
using System.Windows;
using TempoDesktop.ViewModels;
using Wpf.Ui.Controls;

namespace TempoDesktop.Views;

public partial class SettingsWindow : FluentWindow
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
    }

    private void OnResetHotkeysClicked(object sender, RoutedEventArgs e)
    {
        _viewModel.ResetHotkeysToDefault();
    }

    private void OnOpenCrashLogClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(appData);
            string logPath = Path.Combine(appData, "crash.log");
            if (!File.Exists(logPath))
            {
                File.WriteAllText(logPath, $"[Tempo Desktop Crash Log - Created {DateTime.Now}]\n");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = logPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Could not open crash log: {ex.Message}");
        }
    }

    private void OnOpenTelemetryLogClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(appData);
            string logPath = Path.Combine(appData, "telemetry.jsonl");
            if (!File.Exists(logPath))
            {
                File.WriteAllText(logPath, $"# Tempo Desktop Telemetry Log\n");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = logPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Could not open telemetry log: {ex.Message}");
        }
    }
}
