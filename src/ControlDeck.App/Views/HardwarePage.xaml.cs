using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ControlDeck.App.Views;

public sealed partial class HardwarePage : Page
{
    private readonly MainWindow _mainWindow;
    private readonly FluentMotionHelper _motionHelper;

    public HardwareViewModel ViewModel { get; }
    public PowerViewModel PowerVm { get; }
    public WindowsViewModel WindowsVm { get; }
    public AppStrings Strings => AppStrings.Instance;

    public HardwarePage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<HardwareViewModel>();
        PowerVm = App.CurrentApp.Services.GetRequiredService<PowerViewModel>();
        WindowsVm = App.CurrentApp.Services.GetRequiredService<WindowsViewModel>();
        _mainWindow = App.CurrentApp.Services.GetRequiredService<MainWindow>();
        _motionHelper = App.CurrentApp.Services.GetRequiredService<FluentMotionHelper>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnDeckShown()
    {
        _ = ViewModel.RefreshAllAsync();
        PowerVm.RefreshVpnCardOnShown();
        WindowsVm.RefreshOpenWindows();
        MonitorMapControl.RefreshMap();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        PowerVm.ConfirmationRequested = ConfirmPowerActionAsync;
        PowerVm.MainWindowHandleProvider = () => _mainWindow.WindowHandle;
        WindowsVm.MainWindowHandleProvider = () => _mainWindow.WindowHandle;
        WindowsVm.HungListAppeared += OnHungListAppeared;
        _ = ViewModel.RefreshAllAsync();
        PowerVm.RefreshVpnCardOnShown();
        WindowsVm.RefreshOpenWindows();
        MonitorMapControl.RefreshMap();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        WindowsVm.HungListAppeared -= OnHungListAppeared;
        if (PowerVm.ConfirmationRequested == ConfirmPowerActionAsync)
            PowerVm.ConfirmationRequested = null;
    }

    private void OnHungListAppeared(object? sender, EventArgs e)
    {
        _motionHelper.AnimateCardReveal(HungWindowsCard);
    }

    private void AudioDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AudioDeviceInfo device })
        {
            ViewModel.SelectAudioDeviceCommand.Execute(device);
        }
    }

    private void InputDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AudioDeviceInfo device })
        {
            ViewModel.SelectInputDeviceCommand.Execute(device);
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

    private void ForceKillHungButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WindowEntry entry })
            WindowsVm.ForceKillHungWindowCommand.Execute(entry);
    }

    private void RemoveWhitelistButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
            WindowsVm.RemoveFromWhitelistCommand.Execute(name);
    }

    private void AddOpenWindowToWhitelist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WindowEntry entry })
            WindowsVm.AddWindowToWhitelistCommand.Execute(entry);
    }

    private void WhitelistInputBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            WindowsVm.AddToWhitelistCommand.Execute(null);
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
