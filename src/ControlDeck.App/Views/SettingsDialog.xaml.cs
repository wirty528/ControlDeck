using System.Diagnostics;
using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ControlDeck.App.Views;

public sealed partial class SettingsDialog : ContentDialog
{
    public SettingsViewModel ViewModel { get; }
    public AppStrings Strings => AppStrings.Instance;
    public Func<bool>? PinTrayIconAction { get; set; }
    public Action? ReplayOnboardingAction { get; set; }
    public Func<Task<UpdateCheckResult>>? CheckUpdatesAction { get; set; }
    public Action<UpdateReleaseInfo>? InstallUpdateAction { get; set; }

    private UpdateReleaseInfo? _foundRelease;

    public SettingsDialog(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    private void PinTrayIcon_Click(object sender, RoutedEventArgs e)
    {
        bool ok = PinTrayIconAction?.Invoke() ?? false;
        PinStatusText.Text = ok
            ? Loc.Pick("Значок закреплён в видимой области трея Windows 11.", "Icon pinned to the visible Windows 11 taskbar tray.")
            : Loc.Pick("Не удалось найти запись значка в реестре. Попробуйте перезапустить пульт.", "Could not find tray icon entry in registry. Try restarting Control Deck.");
        PinStatusText.Visibility = Visibility.Visible;
    }

    private void ReplayOnboarding_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        ReplayOnboardingAction?.Invoke();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (CheckUpdatesAction is null)
            return;

        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = Strings.CheckingUpdates;
        UpdateStatusText.Visibility = Visibility.Visible;

        try
        {
            var result = await CheckUpdatesAction();
            UpdateStatusText.Text = result.StatusMessage;

            if (result.IsUpdateAvailable && result.LatestRelease is not null)
            {
                _foundRelease = result.LatestRelease;
                InstallUpdateButton.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_foundRelease is null)
            return;

        var release = _foundRelease;
        Hide();
        InstallUpdateAction?.Invoke(release);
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
