using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ControlDeck.App.Helpers;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.App.ViewModels;

public sealed partial class SelectableActivityItem : ObservableObject
{
    public DetectedActivity Activity { get; }

    [ObservableProperty]
    private bool _isSelected = true;

    public string Title => Activity.DisplayTitle;
    public string CategoryLabel => Activity.Category.ToDisplayName();
    public string ReasonSummary => Activity.ReasonSummary;

    public SelectableActivityItem(DetectedActivity activity)
    {
        Activity = activity;
    }
}

public sealed partial class PowerViewModel : ObservableObject, IDisposable
{
    private static readonly PowerAction[] TimerActions =
    [
        PowerAction.Shutdown,
        PowerAction.Restart,
        PowerAction.Sleep,
        PowerAction.Hibernate
    ];

    private static readonly PowerAction[] SmartActions =
    [
        PowerAction.Shutdown,
        PowerAction.Sleep,
        PowerAction.Hibernate
    ];

    private readonly IPowerService _powerService;
    private readonly ITimerService _timerService;
    private readonly ISmartShutdownService _smartShutdownService;
    private readonly IWindowManagerService _windowManagerService;
    private readonly ISettingsService _settingsService;
    private readonly ILateNightWatcherService _lateNightWatcher;
    private readonly IVpnService _vpnService;
    private readonly MainViewModel _mainViewModel;
    private readonly UiDispatcher _dispatcher;

    private bool _suppressCaffeineSelection;
    private bool _suppressLidSync;
    private bool _suppressVpnSync;
    private CancellationTokenSource? _scanCts;
    private VpnEntry? _activeVpn;

    public Func<PowerAction, Task<bool>>? ConfirmationRequested { get; set; }
    public Func<nint>? MainWindowHandleProvider { get; set; }

    public event EventHandler? ActiveTimerAppeared;
    public event EventHandler? SmartWarningAppeared;
    public event EventHandler? FocusTimerSectionRequested;

    public ObservableCollection<SelectableActivityItem> SmartDetectedActivities { get; } = [];
    public ObservableCollection<DetectedActivity> SmartTrackedActivities { get; } = [];
    public ObservableCollection<VpnEntry> DiscoveredVpns { get; } = [];

    [ObservableProperty]
    private int _selectedTimerActionIndex;

    [ObservableProperty]
    private double _customMinutes = 45;

    [ObservableProperty]
    private bool _isTimerActive;

    [ObservableProperty]
    private string _timerActionLabel = string.Empty;

    [ObservableProperty]
    private string _timerCountdownText = "00:00";

    [ObservableProperty]
    private string _timerEndsAtLabel = string.Empty;

    // Smart Shutdown scenario state
    [ObservableProperty]
    private int _selectedSmartActionIndex; // 0 = Выключение, 1 = Сон, 2 = Гибернация

    [ObservableProperty]
    private bool _isSmartIdle = true;

    [ObservableProperty]
    private bool _isSmartScanning;

    [ObservableProperty]
    private bool _isSmartAwaitingConfirmation;

    [ObservableProperty]
    private bool _isSmartNotFound;

    [ObservableProperty]
    private bool _isSmartMonitoring;

    [ObservableProperty]
    private bool _isSmartWarningCountdown;

    [ObservableProperty]
    private string _smartStatusDetail = "Найдёт активную загрузку или рендеринг и выполнит действие после их окончания.";

    [ObservableProperty]
    private string _smartActionLabel = "Выключение";

    [ObservableProperty]
    private string _smartWarningCountdownText = "00:30";

    // Caffeine & Lid-Closed mode
    [ObservableProperty]
    private int _selectedCaffeineIndex;

    [ObservableProperty]
    private bool _isCaffeineActive;

    [ObservableProperty]
    private string _caffeineDescription = "Система и дисплей переходят в сон по стандартному расписанию.";

    [ObservableProperty]
    private bool _hasLid;

    [ObservableProperty]
    private bool _isKeepAwakeWithLidClosed;

    [ObservableProperty]
    private string _lidKeepAwakeDescription = LidKeepAwakeState.Disabled.Description;

    // Late-Night inline suggestion banner
    [ObservableProperty]
    private bool _hasLateNightSuggestion;

    [ObservableProperty]
    private string _lateNightMessage = string.Empty;

    [ObservableProperty]
    private bool _lateNightDontAskAgain;

    // Quick VPN card (First-screen setup & toggle)
    [ObservableProperty]
    private bool _isVpnSetupPrompt = true;

    [ObservableProperty]
    private bool _isVpnScanning;

    [ObservableProperty]
    private bool _isVpnChoosing;

    [ObservableProperty]
    private bool _isVpnNotFound;

    [ObservableProperty]
    private bool _isVpnReady;

    [ObservableProperty]
    private bool _isVpnEnabled;

    [ObservableProperty]
    private bool _isVpnBusy;

    [ObservableProperty]
    private string _vpnDisplayName = "VPN";

    [ObservableProperty]
    private string _vpnStatusText = string.Empty;

    public PowerViewModel(
        IPowerService powerService,
        ITimerService timerService,
        ISmartShutdownService smartShutdownService,
        IWindowManagerService windowManagerService,
        ISettingsService settingsService,
        ILateNightWatcherService lateNightWatcher,
        IVpnService vpnService,
        MainViewModel mainViewModel,
        UiDispatcher dispatcher)
    {
        _powerService = powerService;
        _timerService = timerService;
        _smartShutdownService = smartShutdownService;
        _windowManagerService = windowManagerService;
        _settingsService = settingsService;
        _lateNightWatcher = lateNightWatcher;
        _vpnService = vpnService;
        _mainViewModel = mainViewModel;
        _dispatcher = dispatcher;

        int defaultIdx = Array.IndexOf(TimerActions, _settingsService.Current.DefaultTimerAction);
        SelectedTimerActionIndex = defaultIdx >= 0 ? defaultIdx : 0;

        ApplyTimerState(_timerService.CurrentState, notifyReveal: false);
        ApplySmartShutdownState(_smartShutdownService.CurrentState, notifyWarningReveal: false);
        ApplyCaffeineState(_powerService.CurrentCaffeineState);
        HasLid = _powerService.GetDeviceFormFactor().HasLid;
        ApplyLidState(_powerService.CurrentLidKeepAwakeState);

        _timerService.StateChanged += OnTimerStateChanged;
        _smartShutdownService.StateChanged += OnSmartShutdownStateChanged;
        _powerService.CaffeineStateChanged += OnCaffeineStateChanged;
        _powerService.LidKeepAwakeStateChanged += OnLidStateChanged;
        Loc.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string lang)
    {
        _dispatcher.Enqueue(() =>
        {
            ApplyTimerState(_timerService.CurrentState, notifyReveal: false);
            ApplySmartShutdownState(_smartShutdownService.CurrentState, notifyWarningReveal: false);
            ApplyCaffeineState(_powerService.CurrentCaffeineState);
            ApplyLidState(_powerService.CurrentLidKeepAwakeState);
        });
    }

    public void PresentLateNightSuggestion(IReadOnlyList<DetectedActivity> activities)
    {
        if (activities.Count == 0)
            return;

        _dispatcher.Enqueue(() =>
        {
            var first = activities[0];
            LateNightDontAskAgain = false;
            LateNightMessage = Loc.Pick(
                $"Идёт {first.Category.ToDisplayName().ToLowerInvariant()} ({first.DisplayTitle}). Вы заработались — лучше пойти отдохнуть, а ваш процесс завершится сам.",
                $"Active {first.Category.ToDisplayName().ToLowerInvariant()} ({first.DisplayTitle}). You've been working late — go get some rest while your task finishes on its own.");
            HasLateNightSuggestion = true;
        });
    }

    public void DismissLateNightSuggestion()
    {
        _dispatcher.Enqueue(() => HasLateNightSuggestion = false);
    }

    [RelayCommand]
    private async Task AcceptLateNightSuggestionAsync()
    {
        HasLateNightSuggestion = false;
        await StartSmartShutdownScanAsync();
    }

    [RelayCommand]
    private void DeclineLateNightSuggestion()
    {
        HasLateNightSuggestion = false;
        if (LateNightDontAskAgain)
        {
            _lateNightWatcher.DisablePermanently();
            _mainViewModel.ShowStatus("Ночные предложения отключены. Включить можно в параметрах пульта.");
        }
        else
        {
            _lateNightWatcher.DeclineForCooldown();
        }
    }

    partial void OnIsKeepAwakeWithLidClosedChanged(bool value)
    {
        if (_suppressLidSync)
            return;

        var res = _powerService.SetKeepAwakeWithLidClosed(value);
        _mainViewModel.ShowStatus(res);

        if (!res.Success)
        {
            _suppressLidSync = true;
            IsKeepAwakeWithLidClosed = !value;
            _suppressLidSync = false;
        }
    }

    partial void OnSelectedCaffeineIndexChanged(int value)
    {
        if (_suppressCaffeineSelection)
            return;

        var mode = value switch
        {
            1 => CaffeineDuration.OneHour,
            2 => CaffeineDuration.TwoHours,
            3 => CaffeineDuration.Indefinite,
            _ => CaffeineDuration.Off
        };

        var result = _powerService.SetCaffeine(mode);
        _mainViewModel.ShowStatus(result);
    }

    [RelayCommand]
    private async Task ExecuteInstantActionAsync(string actionKey)
    {
        if (!Enum.TryParse<PowerAction>(actionKey, ignoreCase: true, out var action))
            return;

        if (action.RequiresConfirmation() && ConfirmationRequested is not null)
        {
            bool confirmed = await ConfirmationRequested(action);
            if (!confirmed)
                return;
        }

        var result = _powerService.ExecuteAction(action);
        _mainViewModel.ShowStatus(result);
    }

    [RelayCommand]
    private async Task StartSmartShutdownScanAsync()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();

        var action = GetSelectedSmartAction();
        await _smartShutdownService.ScanForActiveTasksAsync(action, _scanCts.Token);
    }

    [RelayCommand]
    private void ConfirmSmartShutdown()
    {
        var selected = SmartDetectedActivities
            .Where(static item => item.IsSelected)
            .Select(static item => item.Activity)
            .ToList();

        if (selected.Count == 0)
        {
            _mainViewModel.ShowStatus("Отметьте хотя бы один процесс для отслеживания.", isError: true);
            return;
        }

        var action = GetSelectedSmartAction();
        var result = _smartShutdownService.ConfirmAndStartMonitoring(action, selected);
        if (result.Success)
        {
            // Softly minimize all other windows, leaving only Control Deck visible.
            nint ownHwnd = MainWindowHandleProvider?.Invoke() ?? 0;
            int minimizedCount = _windowManagerService.MinimizeAllWindowsExcept(ownHwnd);
            string suffix = minimizedCount > 0 ? $" Свёрнуто окон: {minimizedCount}." : string.Empty;
            _mainViewModel.ShowStatus($"Умное выключение запущено ({action.ToDisplayName()}).{suffix}");
        }
        else
        {
            _mainViewModel.ShowStatus(result);
        }
    }

    [RelayCommand]
    private void CancelSmartShutdown()
    {
        _scanCts?.Cancel();
        var result = _smartShutdownService.Cancel();
        _mainViewModel.ShowStatus(result);
    }

    [RelayCommand]
    private void SwitchToDelayedTimer()
    {
        _smartShutdownService.Cancel();
        var chosen = GetSelectedSmartAction();
        int idx = Array.IndexOf(TimerActions, chosen);
        if (idx >= 0)
            SelectedTimerActionIndex = idx;

        FocusTimerSectionRequested?.Invoke(this, EventArgs.Empty);
        _mainViewModel.ShowStatus("Выберите время в блоке отложенного таймера.");
    }

    [RelayCommand]
    private void StartPresetTimer(string minutesText)
    {
        if (!int.TryParse(minutesText, out int minutes) || minutes <= 0)
            return;

        StartTimerCore(TimeSpan.FromMinutes(minutes));
    }

    [RelayCommand]
    private void StartCustomTimer()
    {
        if (double.IsNaN(CustomMinutes) || CustomMinutes < 1)
        {
            _mainViewModel.ShowStatus("Введите значение от 1 до 1440 минут.", isError: true);
            return;
        }

        int minutes = Math.Clamp((int)Math.Round(CustomMinutes), 1, 1440);
        StartTimerCore(TimeSpan.FromMinutes(minutes));
    }

    [RelayCommand]
    private void ExtendTimer15Min()
    {
        var result = _timerService.Extend(TimeSpan.FromMinutes(15));
        _mainViewModel.ShowStatus(result);
    }

    [RelayCommand]
    private void CancelTimer()
    {
        var result = _timerService.Cancel();
        _mainViewModel.ShowStatus(result);
    }

    private PowerAction GetSelectedSmartAction()
        => SmartActions[Math.Clamp(SelectedSmartActionIndex, 0, SmartActions.Length - 1)];

    private void StartTimerCore(TimeSpan duration)
    {
        var action = TimerActions[Math.Clamp(SelectedTimerActionIndex, 0, TimerActions.Length - 1)];
        bool wasActive = IsTimerActive;
        var result = _timerService.Start(action, duration);
        _mainViewModel.ShowStatus(result);

        if (result.Success && !wasActive)
        {
            ActiveTimerAppeared?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnTimerStateChanged(object? sender, PowerTimerState state)
    {
        _dispatcher.Enqueue(() =>
        {
            bool newlyActivated = !IsTimerActive && state.IsActive;
            ApplyTimerState(state, newlyActivated);
        });
    }

    private void OnSmartShutdownStateChanged(object? sender, SmartShutdownState state)
    {
        _dispatcher.Enqueue(() =>
        {
            bool enteredWarning = !IsSmartWarningCountdown && state.Phase == SmartShutdownPhase.WarningCountdown;
            ApplySmartShutdownState(state, enteredWarning);
        });
    }

    private void OnCaffeineStateChanged(object? sender, CaffeineState state)
    {
        _dispatcher.Enqueue(() => ApplyCaffeineState(state));
    }

    private void OnLidStateChanged(object? sender, LidKeepAwakeState state)
    {
        _dispatcher.Enqueue(() => ApplyLidState(state));
    }

    private void ApplyLidState(LidKeepAwakeState state)
    {
        _suppressLidSync = true;
        try
        {
            IsKeepAwakeWithLidClosed = state.IsEnabled;
            LidKeepAwakeDescription = state.Description;
        }
        finally
        {
            _suppressLidSync = false;
        }
    }

    private void ApplyTimerState(PowerTimerState state, bool notifyReveal)
    {
        IsTimerActive = state.IsActive;
        TimerActionLabel = state.IsActive ? state.Action.ToDisplayName() : string.Empty;
        TimerCountdownText = state.FormatRemaining();
        TimerEndsAtLabel = state.IsActive && state.EndsAt is not null
            ? Loc.Pick($"Сработает в {state.EndsAt.Value.ToLocalTime():HH:mm}", $"Runs at {state.EndsAt.Value.ToLocalTime():HH:mm}")
            : string.Empty;

        if (notifyReveal)
        {
            ActiveTimerAppeared?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplySmartShutdownState(SmartShutdownState state, bool notifyWarningReveal)
    {
        IsSmartIdle = state.Phase == SmartShutdownPhase.Idle;
        IsSmartScanning = state.Phase == SmartShutdownPhase.Scanning;
        IsSmartAwaitingConfirmation = state.Phase == SmartShutdownPhase.AwaitingConfirmation;
        IsSmartNotFound = state.Phase == SmartShutdownPhase.NotFound;
        IsSmartMonitoring = state.Phase == SmartShutdownPhase.Monitoring;
        IsSmartWarningCountdown = state.Phase == SmartShutdownPhase.WarningCountdown;

        SmartStatusDetail = state.StatusDetail;
        SmartActionLabel = state.TargetAction.ToDisplayName();
        SmartWarningCountdownText = $"00:{Math.Clamp(state.WarningSecondsRemaining, 0, 59):D2}";

        if (state.Phase == SmartShutdownPhase.AwaitingConfirmation)
        {
            SmartDetectedActivities.Clear();
            foreach (var item in state.Activities)
                SmartDetectedActivities.Add(new SelectableActivityItem(item));
        }

        if (state.Phase is SmartShutdownPhase.Monitoring or SmartShutdownPhase.WarningCountdown)
        {
            SmartTrackedActivities.Clear();
            foreach (var item in state.Activities)
                SmartTrackedActivities.Add(item);
        }
        else if (state.Phase == SmartShutdownPhase.Idle)
        {
            SmartDetectedActivities.Clear();
            SmartTrackedActivities.Clear();
        }

        if (notifyWarningReveal)
        {
            SmartWarningAppeared?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyCaffeineState(CaffeineState state)
    {
        _suppressCaffeineSelection = true;
        try
        {
            SelectedCaffeineIndex = state.Mode switch
            {
                CaffeineDuration.OneHour => 1,
                CaffeineDuration.TwoHours => 2,
                CaffeineDuration.Indefinite => 3,
                _ => 0
            };
        }
        finally
        {
            _suppressCaffeineSelection = false;
        }

        IsCaffeineActive = state.IsActive;
        CaffeineDescription = state.Mode switch
        {
            CaffeineDuration.Off => Loc.Pick("Система и дисплей переходят в сон по стандартному расписанию.", "System and display follow your normal sleep schedule."),
            CaffeineDuration.Indefinite => Loc.Pick("Активен бессрочно — экран не гаснет, ПК не уходит в сон.", "Active indefinitely — display and PC stay awake."),
            _ when state.EndsAt is not null => Loc.Pick(
                $"Активен до {state.EndsAt.Value.ToLocalTime():HH:mm} — экран не гаснет, ПК не уходит в сон.",
                $"Active until {state.EndsAt.Value.ToLocalTime():HH:mm} — display and PC stay awake."),
            _ => Loc.Pick("Режим активен.", "Mode active.")
        };
    }

    public void Dispose()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _timerService.StateChanged -= OnTimerStateChanged;
        _smartShutdownService.StateChanged -= OnSmartShutdownStateChanged;
        _powerService.CaffeineStateChanged -= OnCaffeineStateChanged;
        _powerService.LidKeepAwakeStateChanged -= OnLidStateChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
    }

    public void RefreshVpnCardOnShown()
    {
        var settings = _settingsService.Current;
        if (!settings.VpnSetupCompleted || string.IsNullOrWhiteSpace(settings.SelectedVpnId))
        {
            if (!IsVpnScanning && !IsVpnChoosing && !IsVpnNotFound)
            {
                SetVpnCardPhase(setupPrompt: true);
            }
            return;
        }

        _ = RefreshSelectedVpnAsync(settings.SelectedVpnId);
    }

    [RelayCommand]
    private async Task StartVpnScanAsync()
    {
        SetVpnCardPhase(scanning: true);

        // Run discovery in background + short smooth animation minimum so the user sees the scan cleanly.
        var scanTask = Task.Run(() => _vpnService.GetSnapshot());
        await Task.WhenAll(scanTask, Task.Delay(950));
        var snapshot = scanTask.Result;

        _dispatcher.Enqueue(() =>
        {
            DiscoveredVpns.Clear();
            foreach (var p in snapshot.Providers)
                DiscoveredVpns.Add(p);

            if (DiscoveredVpns.Count == 0)
            {
                SetVpnCardPhase(notFound: true);
            }
            else
            {
                SetVpnCardPhase(choosing: true);
            }
        });
    }

    [RelayCommand]
    private void SelectVpnProvider(VpnEntry? entry)
    {
        if (entry is null) return;

        var updated = _settingsService.Current;
        updated.VpnSetupCompleted = true;
        updated.SelectedVpnId = entry.Id;
        _settingsService.Save(updated);

        ApplyActiveVpn(entry);
        SetVpnCardPhase(ready: true);
    }

    [RelayCommand]
    private void CancelVpnChoose()
    {
        if (_activeVpn is not null && _settingsService.Current.VpnSetupCompleted)
            SetVpnCardPhase(ready: true);
        else
            SetVpnCardPhase(setupPrompt: true);
    }

    [RelayCommand]
    private void OpenVpnApp()
    {
        var res = _vpnService.OpenVpnApp(_activeVpn);
        if (!res.Success)
            _mainViewModel.ShowStatus(res);
    }

    partial void OnIsVpnEnabledChanged(bool value)
    {
        if (_suppressVpnSync || _activeVpn is null || IsVpnBusy)
            return;

        _ = ToggleVpnAsync(_activeVpn, value);
    }

    private async Task ToggleVpnAsync(VpnEntry entry, bool enable)
    {
        IsVpnBusy = true;
        VpnStatusText = enable
            ? Loc.Pick("Подключение…", "Connecting…")
            : Loc.Pick("Отключение…", "Disconnecting…");

        try
        {
            var res = await _vpnService.SetVpnEnabledAsync(entry, enable);
            _mainViewModel.ShowStatus(res);

            await Task.Delay(400);
            var snapshot = await Task.Run(() => _vpnService.GetSnapshot());
            var updated = snapshot.Providers.FirstOrDefault(p => string.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
                          ?? entry;
            _dispatcher.Enqueue(() => ApplyActiveVpn(updated));
        }
        finally
        {
            _dispatcher.Enqueue(() => IsVpnBusy = false);
        }
    }

    private async Task RefreshSelectedVpnAsync(string selectedId)
    {
        var snapshot = await Task.Run(() => _vpnService.GetSnapshot());
        var found = snapshot.Providers.FirstOrDefault(p => string.Equals(p.Id, selectedId, StringComparison.OrdinalIgnoreCase));

        _dispatcher.Enqueue(() =>
        {
            if (found is null)
            {
                SetVpnCardPhase(setupPrompt: true);
                return;
            }

            ApplyActiveVpn(found);
            if (!IsVpnScanning && !IsVpnChoosing)
            {
                SetVpnCardPhase(ready: true);
            }
        });
    }

    private void ApplyActiveVpn(VpnEntry entry)
    {
        _suppressVpnSync = true;
        try
        {
            _activeVpn = entry;
            VpnDisplayName = entry.Name;
            IsVpnEnabled = entry.IsConnected;
            VpnStatusText = entry.IsConnected
                ? Loc.Pick("Подключено", "Connected")
                : entry.SupportsDirectToggle
                    ? Loc.Pick("Отключено • быстрое переключение", "Disconnected • quick toggle")
                    : Loc.Pick("Отключено", "Disconnected");
        }
        finally
        {
            _suppressVpnSync = false;
        }
    }

    private void SetVpnCardPhase(
        bool setupPrompt = false,
        bool scanning = false,
        bool choosing = false,
        bool notFound = false,
        bool ready = false)
    {
        IsVpnSetupPrompt = setupPrompt;
        IsVpnScanning = scanning;
        IsVpnChoosing = choosing;
        IsVpnNotFound = notFound;
        IsVpnReady = ready;
    }
}
