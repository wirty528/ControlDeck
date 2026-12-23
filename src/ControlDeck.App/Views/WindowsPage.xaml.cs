using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ControlDeck.App.Views;

public sealed partial class WindowsPage : Page
{
    private readonly MainWindow _mainWindow;
    private readonly IResourceOptimizationService _resourceOptimization;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _telemetryTimer;

    public WindowsViewModel ViewModel { get; }
    public HardwareViewModel HardwareVm { get; }
    public AppStrings Strings => AppStrings.Instance;

    public WindowsPage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<WindowsViewModel>();
        HardwareVm = App.CurrentApp.Services.GetRequiredService<HardwareViewModel>();
        _mainWindow = App.CurrentApp.Services.GetRequiredService<MainWindow>();
        _resourceOptimization = App.CurrentApp.Services.GetRequiredService<IResourceOptimizationService>();

        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnDeckShown()
    {
        _ = ViewModel.RefreshAllAsync();
        HardwareVm.RefreshTelemetryOnly();
        StartTelemetryTimer();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.MainWindowHandleProvider = () => _mainWindow.WindowHandle;
        _mainWindow.DeckVisibilityChanged += OnDeckVisibilityChanged;
        _resourceOptimization.EcoModeChanged += OnEcoModeChanged;
        _ = ViewModel.RefreshAllAsync();
        HardwareVm.RefreshTelemetryOnly();
        StartTelemetryTimer();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _mainWindow.DeckVisibilityChanged -= OnDeckVisibilityChanged;
        _resourceOptimization.EcoModeChanged -= OnEcoModeChanged;
        StopTelemetryTimer();
    }

    private void OnDeckVisibilityChanged(object? sender, bool isVisible)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (isVisible)
                StartTelemetryTimer();
            else
                StopTelemetryTimer();
        });
    }

    private void OnEcoModeChanged(object? sender, bool isEco)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (isEco)
                StopTelemetryTimer();
            else
                StartTelemetryTimer();
        });
    }

    private void StartTelemetryTimer()
    {
        // Zero background polling in Game Eco Mode.
        if (_resourceOptimization.IsEcoModeActive)
        {
            StopTelemetryTimer();
            return;
        }

        if (_telemetryTimer is not null)
        {
            if (!_telemetryTimer.IsRunning)
                _telemetryTimer.Start();
            return;
        }

        _telemetryTimer = DispatcherQueue.CreateTimer();
        _telemetryTimer.Interval = TimeSpan.FromSeconds(2.0);
        _telemetryTimer.Tick += (_, _) => HardwareVm.RefreshTelemetryOnly();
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

    private void TerminateProcessButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProcessInfoEntry proc })
        {
            ViewModel.TerminateHeavyProcessCommand.Execute(proc);
        }
    }
}
