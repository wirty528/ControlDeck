using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ControlDeck.App.Views;

public sealed partial class HardwarePage : Page
{
    private readonly MainWindow _mainWindow;

    public HardwareViewModel ViewModel { get; }
    public PowerViewModel PowerVm { get; }
    public AppStrings Strings => AppStrings.Instance;

    public HardwarePage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<HardwareViewModel>();
        PowerVm = App.CurrentApp.Services.GetRequiredService<PowerViewModel>();
        _mainWindow = App.CurrentApp.Services.GetRequiredService<MainWindow>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnDeckShown()
    {
        _ = ViewModel.RefreshAllAsync();
        PowerVm.RefreshVpnCardOnShown();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        PowerVm.ConfirmationRequested = ConfirmPowerActionAsync;
        PowerVm.MainWindowHandleProvider = () => _mainWindow.WindowHandle;
        _ = ViewModel.RefreshAllAsync();
        PowerVm.RefreshVpnCardOnShown();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (PowerVm.ConfirmationRequested == ConfirmPowerActionAsync)
            PowerVm.ConfirmationRequested = null;
    }

    private void AudioDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AudioDeviceInfo device })
        {
            ViewModel.SelectAudioDeviceCommand.Execute(device);
        }
    }

    private void BrightnessSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        ViewModel.CommitBrightnessFinalValue();
    }

    private void VpnChoiceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: VpnEntry entry })
        {
            PowerVm.SelectVpnProviderCommand.Execute(entry);
        }
    }

    private async Task<bool> ConfirmPowerActionAsync(PowerAction action)
    {
        _mainWindow.SetDialogOpen(true);
        try
        {
            string title = action == PowerAction.Shutdown
                ? Loc.Pick("Выключить компьютер?", "Shut down your PC?")
                : Loc.Pick("Перезагрузить компьютер?", "Restart your PC?");

            string body = action == PowerAction.Shutdown
                ? Loc.Pick("Несохранённые данные в открытых программах могут быть потеряны.", "Unsaved work in open apps may be lost.")
                : Loc.Pick("Компьютер закроет все программы и выполнит перезагрузку.", "Windows will close all apps and restart.");

            var dialog = new ContentDialog
            {
                Title = title,
                Content = body,
                PrimaryButtonText = action.ToDisplayName(),
                CloseButtonText = Loc.Pick("Отмена", "Cancel"),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme
            };

            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary;
        }
        finally
        {
            _mainWindow.SetDialogOpen(false);
        }
    }
}
