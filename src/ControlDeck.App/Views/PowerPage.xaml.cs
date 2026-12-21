using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ControlDeck.App.Views;

public sealed partial class PowerPage : Page
{
    private readonly FluentMotionHelper _motionHelper;
    private readonly MainWindow _mainWindow;

    public PowerViewModel ViewModel { get; }

    public PowerPage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<PowerViewModel>();
        _motionHelper = App.CurrentApp.Services.GetRequiredService<FluentMotionHelper>();
        _mainWindow = App.CurrentApp.Services.GetRequiredService<MainWindow>();

        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.ConfirmationRequested = ConfirmPowerActionAsync;
        ViewModel.MainWindowHandleProvider = () => _mainWindow.WindowHandle;
        ViewModel.ActiveTimerAppeared += OnActiveTimerAppeared;
        ViewModel.SmartWarningAppeared += OnSmartWarningAppeared;
        ViewModel.FocusTimerSectionRequested += OnFocusTimerSectionRequested;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.ActiveTimerAppeared -= OnActiveTimerAppeared;
        ViewModel.SmartWarningAppeared -= OnSmartWarningAppeared;
        ViewModel.FocusTimerSectionRequested -= OnFocusTimerSectionRequested;
        if (ViewModel.ConfirmationRequested == ConfirmPowerActionAsync)
            ViewModel.ConfirmationRequested = null;
    }

    private void OnActiveTimerAppeared(object? sender, EventArgs e)
    {
        _motionHelper.AnimateCardReveal(ActiveTimerCard);
    }

    private void OnSmartWarningAppeared(object? sender, EventArgs e)
    {
        _motionHelper.AnimateCardReveal(SmartWarningCard);
        PageScrollViewer.ChangeView(null, 0, null);
    }

    private void OnFocusTimerSectionRequested(object? sender, EventArgs e)
    {
        DelayedTimerSection.StartBringIntoView();
        CustomMinutesBox.Focus(FocusState.Programmatic);
    }

    private async Task<bool> ConfirmPowerActionAsync(PowerAction action)
    {
        _mainWindow.SetDialogOpen(true);
        try
        {
            string title = action == PowerAction.Shutdown
                ? "Выключить компьютер?"
                : "Перезагрузить компьютер?";

            string body = action == PowerAction.Shutdown
                ? "Несохранённые данные в открытых программах могут быть потеряны."
                : "Компьютер закроет все программы и выполнит перезагрузку.";

            var dialog = new ContentDialog
            {
                Title = title,
                Content = body,
                PrimaryButtonText = action.ToDisplayName(),
                CloseButtonText = "Отмена",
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
