using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ControlDeck.App.Helpers;
using ControlDeck.Core.Localization;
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
    private readonly IUpdateService _updateService;
    private readonly ConnectivityMonitor _connectivity;
    private readonly UiDispatcher _dispatcher;

    private CancellationTokenSource? _statusClearCts;
    private UpdateReleaseInfo? _availableRelease;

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

    [ObservableProperty]
    private bool _hasAvailableUpdate;

    [ObservableProperty]
    private string _availableUpdateBannerText = string.Empty;

    [ObservableProperty]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    private double _updateDownloadProgress;

    [ObservableProperty]
    private string _networkGlyph = "\uE701";

    [ObservableProperty]
    private string _networkTooltip = string.Empty;

    [ObservableProperty]
    private bool _isNetworkActive;

    [ObservableProperty]
    private bool _isBluetoothAvailable;

    [ObservableProperty]
    private bool _isBluetoothOn;

    [ObservableProperty]
    private string _bluetoothTooltip = string.Empty;

    [ObservableProperty]
    private bool _isBatteryVisible;

    [ObservableProperty]
    private string _batteryGlyph = "\uE83F";

    [ObservableProperty]
    private string _batteryPercentText = string.Empty;

    [ObservableProperty]
    private string _batteryTooltip = string.Empty;

    private bool _hasBattery;

    public event EventHandler<string>? TrayTooltipChanged;

    public MainViewModel(
        ISettingsService settingsService,
        ITimerService timerService,
        IPowerService powerService,
        ISmartShutdownService smartShutdownService,
        IResourceOptimizationService resourceOptimization,
        IUpdateService updateService,
        ConnectivityMonitor connectivity,
        UiDispatcher dispatcher)
    {
        _connectivity = connectivity;
        _settingsService = settingsService;
        _timerService = timerService;
        _powerService = powerService;
        _smartShutdownService = smartShutdownService;
        _resourceOptimization = resourceOptimization;
        _updateService = updateService;
        _dispatcher = dispatcher;

        HotkeyHint = _settingsService.Current.Hotkey.FormatDisplay();
        IsEcoModeActive = _resourceOptimization.IsEcoModeActive;
        SyncHeaderBadges();
        SyncCaffeineState(_powerService.CurrentCaffeineState);

        _timerService.StateChanged += OnTimerStateChanged;
        _smartShutdownService.StateChanged += OnSmartShutdownStateChanged;
        _powerService.CaffeineStateChanged += OnCaffeineStateChanged;
        _resourceOptimization.EcoModeChanged += OnEcoModeChanged;
        _updateService.UpdateAvailable += OnUpdateAvailable;
        _settingsService.SettingsChanged += OnSettingsChanged;
        _connectivity.Changed += OnConnectivityChanged;
        SyncConnectivity();
        _ = _connectivity.StartAsync();

        try { _hasBattery = _powerService.GetDeviceFormFactor().HasBattery; } catch { _hasBattery = false; }
        if (_hasBattery)
        {
            Windows.System.Power.PowerManager.BatteryStatusChanged += OnPowerEvent;
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged += OnPowerEvent;
            Windows.System.Power.PowerManager.RemainingChargePercentChanged += OnPowerEvent;
            SyncBattery();
        }
    }

    private void OnPowerEvent(object? sender, object e) => _dispatcher.Enqueue(SyncBattery);

    private void SyncBattery()
    {
        try
        {
            var b = _powerService.GetBatteryStatus();
            if (!b.HasBattery)
            {
                IsBatteryVisible = false;
                return;
            }

            int level = Math.Clamp((int)Math.Round(b.ChargePercent / 10.0), 0, 10);
            int code = b.IsPluggedIn
                ? level switch { 10 => 0xEA93, 9 => 0xE83E, _ => 0xE85A + level }
                : level == 10 ? 0xE83F : 0xE850 + level;

            BatteryGlyph = char.ConvertFromUtf32(code);
            BatteryPercentText = $"{b.ChargePercent}%";
            BatteryTooltip = $"{Loc.Pick("Батарея", "Battery")} {b.ChargePercent}% • {b.GetStatusSummary()}";
            IsBatteryVisible = true;
        }
        catch
        {
            IsBatteryVisible = false;
        }
    }

    [RelayCommand]
    private void OpenBatterySettings() => LaunchSettings("ms-settings:batterysaver");

    private void OnConnectivityChanged(object? sender, EventArgs e)
        => _dispatcher.Enqueue(SyncConnectivity);

    private void SyncConnectivity()
    {
        var c = _connectivity;
        if (c.IsEthernetConnected && !c.IsWifiConnected)
        {
            NetworkGlyph = "\uE839";
            IsNetworkActive = true;
            NetworkTooltip = Loc.Pick("Ethernet: подключено", "Ethernet: connected");
        }
        else if (c.IsWifiConnected)
        {
            NetworkGlyph = "\uE701";
            IsNetworkActive = true;
            string ssid = string.IsNullOrWhiteSpace(c.Ssid) ? "Wi-Fi" : c.Ssid!;
            NetworkTooltip = Loc.Pick(
                $"Wi-Fi: {ssid} (сигнал {c.SignalBars}/5)",
                $"Wi-Fi: {ssid} (signal {c.SignalBars}/5)");
        }
        else
        {
            NetworkGlyph = c.HasWifiAdapter ? "\uE701" : "\uE839";
            IsNetworkActive = false;
            NetworkTooltip = c.HasWifiAdapter && !c.IsWifiRadioOn
                ? Loc.Pick("Wi-Fi выключен", "Wi-Fi is off")
                : Loc.Pick("Нет подключения к сети", "No network connection");
        }

        IsBluetoothAvailable = c.HasBluetooth;
        IsBluetoothOn = c.IsBluetoothOn;
        BluetoothTooltip = c.IsBluetoothOn
            ? Loc.Pick("Bluetooth: включён", "Bluetooth: on")
            : Loc.Pick("Bluetooth: выключен", "Bluetooth: off");
    }

    [RelayCommand]
    private void OpenNetworkSettings()
        => LaunchSettings(_connectivity.IsEthernetConnected && !_connectivity.IsWifiConnected
            ? "ms-settings:network-ethernet"
            : "ms-settings:network-wifi");

    [RelayCommand]
    private void OpenBluetoothSettings() => LaunchSettings("ms-settings:bluetooth");

    private void LaunchSettings(string uri)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowStatus(Loc.Pick($"Не удалось открыть параметры: {ex.Message}", $"Could not open Settings: {ex.Message}"), isError: true);
        }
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

    public void PresentAvailableUpdate(UpdateReleaseInfo release)
    {
        _dispatcher.Enqueue(() =>
        {
            _availableRelease = release;
            AvailableUpdateBannerText = FormatUpdateBannerText(release);
            HasAvailableUpdate = true;
        });
    }

    [RelayCommand]
    private async Task InstallUpdateNowAsync()
    {
        var release = _availableRelease ?? _updateService.AvailableUpdate;
        if (release is null || IsDownloadingUpdate)
            return;

        _availableRelease = release;
        HasAvailableUpdate = true;
        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        AvailableUpdateBannerText = Loc.Pick(
            $"Загрузка {release.TagName}…",
            $"Downloading {release.TagName}…");

        var progress = new Progress<double>(pct =>
        {
            _dispatcher.Enqueue(() =>
            {
                UpdateDownloadProgress = pct;
                AvailableUpdateBannerText = Loc.Pick(
                    $"Загрузка {release.TagName}… {pct:F0}%",
                    $"Downloading {release.TagName}… {pct:F0}%");
            });
        });

        var result = await _updateService.DownloadAndApplyUpdateAsync(release, progress);
        if (result.Success)
        {
            ShowStatus(result);
            await Task.Delay(700);
            _dispatcher.Enqueue(() => App.CurrentApp.ShutdownApplication());
        }
        else
        {
            IsDownloadingUpdate = false;
            AvailableUpdateBannerText = FormatUpdateBannerText(release);
            ShowStatus(result);
        }
    }

    [RelayCommand]
    private void SnoozeUpdate()
    {
        _updateService.SnoozeUntilTomorrow();
        _availableRelease = null;
        HasAvailableUpdate = false;
        ShowStatus(Loc.Pick(
            "Напомним об обновлении завтра.",
            "We'll remind you about the update tomorrow."));
    }

    [RelayCommand]
    private void SkipUpdate()
    {
        var release = _availableRelease ?? _updateService.AvailableUpdate;
        if (release is null)
            return;

        string tag = release.TagName;
        _updateService.SkipVersion(tag);
        _availableRelease = null;
        HasAvailableUpdate = false;
        ShowStatus(Loc.Pick(
            $"Версия {tag} пропущена.",
            $"Version {tag} skipped."));
    }

    private static string FormatUpdateBannerText(UpdateReleaseInfo release)
        => Loc.Pick(
            $"Доступно обновление {release.TagName}",
            $"Update {release.TagName} available");

    public string BuildTrayTooltip()
    {
        var smart = _smartShutdownService.CurrentState;
        if (smart.Phase == SmartShutdownPhase.WarningCountdown)
        {
            return Loc.Pick(
                $"Пульт управления — {smart.TargetAction.ToDisplayName()} через {smart.WarningSecondsRemaining} с",
                $"Control Deck — {smart.TargetAction.ToDisplayName()} in {smart.WarningSecondsRemaining}s");
        }

        if (smart.Phase == SmartShutdownPhase.Monitoring)
        {
            return Loc.Pick(
                $"Пульт управления — Умное выключение ({smart.Activities.Count} проц.)",
                $"Control Deck — Smart shutdown ({smart.Activities.Count} task)");
        }

        var timer = _timerService.CurrentState;
        if (timer.IsActive)
        {
            return $"{Loc.Pick("Пульт управления", "Control Deck")} — {timer.Action.ToDisplayName()}: {timer.FormatRemaining()}";
        }

        if (_powerService.CurrentCaffeineState.IsActive)
        {
            return Loc.Pick("Пульт управления — Caffeine активен", "Control Deck — Caffeine active");
        }

        return $"{Loc.Pick("Пульт управления", "Control Deck")} ({HotkeyHint})";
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

    private void OnUpdateAvailable(object? sender, UpdateReleaseInfo release)
        => PresentAvailableUpdate(release);

    private void OnSettingsChanged(object? sender, AppSettings settings)
        => _dispatcher.Enqueue(() =>
        {
            HotkeyHint = settings.Hotkey.FormatDisplay();
            SyncConnectivity();
            if (_hasBattery) SyncBattery();
            if (_availableRelease is not null && !IsDownloadingUpdate)
            {
                AvailableUpdateBannerText = FormatUpdateBannerText(_availableRelease);
            }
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
            ActiveTimerChipText = Loc.Pick("Умное выключение", "Smart shutdown");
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
        _updateService.UpdateAvailable -= OnUpdateAvailable;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _connectivity.Changed -= OnConnectivityChanged;
        if (_hasBattery)
        {
            Windows.System.Power.PowerManager.BatteryStatusChanged -= OnPowerEvent;
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged -= OnPowerEvent;
            Windows.System.Power.PowerManager.RemainingChargePercentChanged -= OnPowerEvent;
        }
        _statusClearCts?.Cancel();
        _statusClearCts?.Dispose();
    }
}
