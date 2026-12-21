using System.Diagnostics;
using ControlDeck.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ControlDeck.App.Views;

public sealed partial class SettingsDialog : ContentDialog
{
    public SettingsViewModel ViewModel { get; }
    public Func<bool>? PinTrayIconAction { get; set; }
    public Action? ReplayOnboardingAction { get; set; }

    public SettingsDialog(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    private void PinTrayIcon_Click(object sender, RoutedEventArgs e)
    {
        bool ok = PinTrayIconAction?.Invoke() ?? false;
        PinStatusText.Text = ok
            ? "Значок закреплён в видимой области трея Windows 11."
            : "Не удалось найти запись значка в реестре. Попробуйте перезапустить пульт.";
        PinStatusText.Visibility = Visibility.Visible;
    }

    private void ReplayOnboarding_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        ReplayOnboardingAction?.Invoke();
    }

    private void OpenConfigFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.GetDirectoryName(ViewModel.SettingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }
}
