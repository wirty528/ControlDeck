using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ControlDeck.App.Views;

public sealed partial class HardwarePage : Page
{
    private DispatcherQueueTimer? _telemetryTimer;
    private readonly MainWindow _mainWindow;

    public HardwareViewModel ViewModel { get; }
    public AppStrings Strings => AppStrings.Instance;

    public HardwarePage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<HardwareViewModel>();
        _mainWindow = App.CurrentApp.Services.GetRequiredService<MainWindow>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnDeckShown()
    {
        _ = ViewModel.RefreshAllAsync();
        StartTelemetryTimer();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _mainWindow.DeckVisibilityChanged += OnDeckVisibilityChanged;
        _ = ViewModel.RefreshAllAsync();
        StartTelemetryTimer();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _mainWindow.DeckVisibilityChanged -= OnDeckVisibilityChanged;
        StopTelemetryTimer();
    }

    private void OnDeckVisibilityChanged(object? sender, bool isVisible)
    {
        if (isVisible)
            StartTelemetryTimer();
        else
            StopTelemetryTimer();
    }

    private void StartTelemetryTimer()
    {
        if (_telemetryTimer is not null)
        {
            if (!_telemetryTimer.IsRunning)
                _telemetryTimer.Start();
            return;
        }

        _telemetryTimer = DispatcherQueue.CreateTimer();
        _telemetryTimer.Interval = TimeSpan.FromSeconds(2.5);
        _telemetryTimer.Tick += (_, _) => ViewModel.RefreshTelemetryOnly();
        _telemetryTimer.Start();
    }

    private void StopTelemetryTimer()
    {
        if (_telemetryTimer is not null)
        {
            _telemetryTimer.Stop();
            _telemetryTimer = null;
        }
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
}
