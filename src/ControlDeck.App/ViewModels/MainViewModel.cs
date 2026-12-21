using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ControlDeck.App.Helpers;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly ITimerService _timerService;
    private readonly IPowerService _powerService;
    private readonly ISmartShutdownService _smartShutdownService;
    private readonly IResourceOptimizationService _resourceOptimization;
    private readonly UiDispatcher _dispatcher;

    private CancellationTokenSource? _statusClearCts;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusOpen;

    [ObservableProperty]
    private bool _isStatusError;

    [ObservableProperty]
    private bool _isTimerActive;

    [ObservableProperty]
    private string _activeTimerChipText = string.Empty;

    [ObservableProperty]
    private bool _isCaffeineActive;

    [ObservableProperty]
    private bool _isEcoModeActive;

    [ObservableProperty]
    private string _hotkeyHint = "Win + Alt + Q";

    public event EventHandler<string>? TrayTooltipChanged;

    public MainViewModel(
        ISettingsService settingsService,
        ITimerService timerService,
        IPowerService powerService,
        ISmartShutdownService smartShutdownService,
        IResourceOptimizationService resourceOptimization,
        UiDispatcher dispatcher)
    {
        _settingsService = settingsService;
        _timerService = timerService;
        _powerService = powerService;
        _smartShutdownService = smartShutdownService;
        _resourceOptimization = resourceOptimization;
        _dispatcher = dispatcher;

        HotkeyHint = _settingsService.Current.Hotkey.FormatDisplay();
        IsEcoModeActive = _resourceOptimization.IsEcoModeActive;
        SyncHeaderBadges();
        SyncCaffeineState(_powerService.CurrentCaffeineState);

        _timerService.StateChanged += OnTimerStateChanged;
        _smartShutdownService.StateChanged += OnSmartShutdownStateChanged;
        _powerService.CaffeineStateChanged += OnCaffeineStateChanged;
        _resourceOptimization.EcoModeChanged += OnEcoModeChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public void ShowStatus(OperationResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Message))
            return;

        ShowStatus(result.Message, isError: !result.Success);
    }

    public void ShowStatus(string message, bool isError = false)
    {
        _dispatcher.Enqueue(() =>
        {
            StatusMessage = message;
            IsStatusError = isError;
            IsStatusOpen = true;

            _statusClearCts?.Cancel();
            _statusClearCts?.Dispose();
            var cts = new CancellationTokenSource();
            _statusClearCts = cts;

            int delayMs = isError ? 6000 : 3800;
            _ = ClearStatusAfterDelayAsync(delayMs, cts.Token);
        });
    }

    [RelayCommand]
    private void DismissStatus()
    {
        IsStatusOpen = false;
    }

    public string BuildTrayTooltip()
    {
        var smart = _smartShutdownService.CurrentState;
        if (smart.Phase == SmartShutdownPhase.WarningCountdown)
        {
            return $"Пульт управления — {smart.TargetAction.ToDisplayName()} через {smart.WarningSecondsRemaining} с";
        }

        if (smart.Phase == SmartShutdownPhase.Monitoring)
        {
            return $"Пульт управления — Умное выключение ({smart.Activities.Count} проц.)";
        }

        var timer = _timerService.CurrentState;
        if (timer.IsActive)
        {
            return $"Пульт управления — {timer.Action.ToDisplayName()}: {timer.FormatRemaining()}";
        }

        if (_powerService.CurrentCaffeineState.IsActive)
        {
            return "Пульт управления — Caffeine активен";
        }

        return $"Пульт управления ({HotkeyHint})";
    }

    private async Task ClearStatusAfterDelayAsync(int delayMs, CancellationToken token)
    {
        try
        {
            await Task.Delay(delayMs, token);
            _dispatcher.Enqueue(() => IsStatusOpen = false);
        }
        catch (TaskCanceledException)
        {
            // Replaced by a newer status message.
        }
    }

    private void OnTimerStateChanged(object? sender, PowerTimerState state)
        => _dispatcher.Enqueue(SyncHeaderBadges);

    private void OnSmartShutdownStateChanged(object? sender, SmartShutdownState state)
        => _dispatcher.Enqueue(SyncHeaderBadges);

    private void OnCaffeineStateChanged(object? sender, CaffeineState state)
        => _dispatcher.Enqueue(() => SyncCaffeineState(state));

    private void OnEcoModeChanged(object? sender, bool isEco)
        => _dispatcher.Enqueue(() => IsEcoModeActive = isEco);

    private void OnSettingsChanged(object? sender, AppSettings settings)
        => _dispatcher.Enqueue(() =>
        {
            HotkeyHint = settings.Hotkey.FormatDisplay();
            TrayTooltipChanged?.Invoke(this, BuildTrayTooltip());
        });

    private void SyncHeaderBadges()
    {
        var smart = _smartShutdownService.CurrentState;
        var timer = _timerService.CurrentState;

        if (smart.Phase == SmartShutdownPhase.WarningCountdown)
        {
            IsTimerActive = true;
            ActiveTimerChipText = $"{smart.TargetAction.ToDisplayName()} • 00:{smart.WarningSecondsRemaining:D2}";
        }
        else if (smart.Phase == SmartShutdownPhase.Monitoring)
        {
            IsTimerActive = true;
            ActiveTimerChipText = "Умное выключение";
        }
        else if (timer.IsActive)
        {
            IsTimerActive = true;
            ActiveTimerChipText = $"{timer.Action.ToDisplayName()} • {timer.FormatRemaining()}";
        }
        else
        {
            IsTimerActive = false;
            ActiveTimerChipText = string.Empty;
        }

        TrayTooltipChanged?.Invoke(this, BuildTrayTooltip());
    }

    private void SyncCaffeineState(CaffeineState state)
    {
        IsCaffeineActive = state.IsActive;
        TrayTooltipChanged?.Invoke(this, BuildTrayTooltip());
    }

    public void Dispose()
    {
        _timerService.StateChanged -= OnTimerStateChanged;
        _smartShutdownService.StateChanged -= OnSmartShutdownStateChanged;
        _powerService.CaffeineStateChanged -= OnCaffeineStateChanged;
        _resourceOptimization.EcoModeChanged -= OnEcoModeChanged;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _statusClearCts?.Cancel();
        _statusClearCts?.Dispose();
    }
}
