using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ControlDeck.App.Helpers;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.App.ViewModels;

public sealed partial class HardwareViewModel : ObservableObject
{
    private readonly IAudioService _audioService;
    private readonly IDisplayService _displayService;
    private readonly IPowerService _powerService;
    private readonly ITelemetryService _telemetryService;
    private readonly IVpnService _vpnService;
    private readonly MainViewModel _mainViewModel;
    private readonly UiDispatcher _dispatcher;

    private bool _suppressAudioSync;
    private bool _suppressBrightnessSync;
    private bool _suppressNightLightSync;
    private bool _suppressVpnSync;
    private DateTime _lastBrightnessApplyUtc = DateTime.MinValue;

    public ObservableCollection<AudioDeviceInfo> AudioDevices { get; } = [];
    public ObservableCollection<VpnEntry> VpnProviders { get; } = [];

    [ObservableProperty]
    private bool _isAudioAvailable = true;

    [ObservableProperty]
    private string _audioStatusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumePercentText))]
    private double _volumePercent;

    public string VolumePercentText => $"{Math.Clamp((int)Math.Round(VolumePercent), 0, 100)}%";

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private string _volumeGlyph = "\uE995";

    [ObservableProperty]
    private string _activeAudioDeviceName = "Устройство вывода";

    [ObservableProperty]
    private bool _isBrightnessSupported;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrightnessLevelText))]
    private double _brightnessLevel = 50;

    public string BrightnessLevelText => $"{Math.Clamp((int)Math.Round(BrightnessLevel), 0, 100)}%";

    [ObservableProperty]
    private string _brightnessSourceText = "Определение монитора…";

    [ObservableProperty]
    private string _brightnessStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _isNightLightSupported = true;

    [ObservableProperty]
    private bool _isNightLightEnabled;

    [ObservableProperty]
    private string _nightLightStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _isPowerSaverActive;

    [ObservableProperty]
    private bool _isBalancedActive;

    [ObservableProperty]
    private bool _isHighPerformanceActive;

    [ObservableProperty]
    private string _activePowerPlanName = "Сбалансированная";

    [ObservableProperty]
    private string _cpuText = "—";

    [ObservableProperty]
    private double _cpuValue;

    [ObservableProperty]
    private string _ramText = "—";

    [ObservableProperty]
    private string _ramSubtext = string.Empty;

    [ObservableProperty]
    private double _ramValue;

    [ObservableProperty]
    private string _diskDriveLabel = "Диск C:";

    [ObservableProperty]
    private string _diskFreeText = "—";

    [ObservableProperty]
    private string _diskSubtext = string.Empty;

    [ObservableProperty]
    private double _diskUsedValue;

    // Laptop Battery status
    [ObservableProperty]
    private bool _showBatterySection;

    [ObservableProperty]
    private string _powerSectionHeader = "Схема питания Windows";

    [ObservableProperty]
    private bool _hasBattery;

    [ObservableProperty]
    private string _batteryPercentText = "100%";

    [ObservableProperty]
    private double _batteryPercentValue = 100;

    [ObservableProperty]
    private string _batteryStatusText = "Питание от сети";

    [ObservableProperty]
    private string _batteryGlyph = "\uE83E";

    [ObservableProperty]
    private bool _isEnergySaverOn;

    // VPN quick toggle
    [ObservableProperty]
    private bool _hasVpnProviders;

    [ObservableProperty]
    private bool _hasMultipleVpnProviders;

    [ObservableProperty]
    private bool _noVpnProviders = true;

    [ObservableProperty]
    private VpnEntry? _selectedVpnProvider;

    [ObservableProperty]
    private bool _isVpnEnabled;

    [ObservableProperty]
    private bool _isVpnBusy;

    [ObservableProperty]
    private string _vpnTitle = "VPN";

    [ObservableProperty]
    private string _vpnStatusText = string.Empty;

    public HardwareViewModel(
        IAudioService audioService,
        IDisplayService displayService,
        IPowerService powerService,
        ITelemetryService telemetryService,
        IVpnService vpnService,
        MainViewModel mainViewModel,
        UiDispatcher dispatcher)
    {
        _audioService = audioService;
        _displayService = displayService;
        _powerService = powerService;
        _telemetryService = telemetryService;
        _vpnService = vpnService;
        _mainViewModel = mainViewModel;
        _dispatcher = dispatcher;
    }

    partial void OnVolumePercentChanged(double value)
    {
        UpdateVolumeGlyph();
        if (_suppressAudioSync) return;

        int percent = Math.Clamp((int)Math.Round(value), 0, 100);
        var res = _audioService.SetVolume(percent);
        if (!res.Success)
        {
            _mainViewModel.ShowStatus(res);
        }
        else if (percent > 0 && IsMuted)
        {
            IsMuted = false;
            UpdateVolumeGlyph();
        }
    }

    partial void OnBrightnessLevelChanged(double value)
    {
        if (_suppressBrightnessSync || !IsBrightnessSupported)
            return;

        // Light throttle for DDC/CI I2C responsiveness while dragging.
        var now = DateTime.UtcNow;
        if ((now - _lastBrightnessApplyUtc).TotalMilliseconds < 65)
            return;
        _lastBrightnessApplyUtc = now;

        int target = Math.Clamp((int)Math.Round(value), 0, 100);
        _ = Task.Run(() =>
        {
            var res = _displayService.SetBrightness(target);
            if (!res.Success)
                _mainViewModel.ShowStatus(res);
        });
    }

    public void CommitBrightnessFinalValue()
    {
        if (_suppressBrightnessSync || !IsBrightnessSupported)
            return;

        int target = Math.Clamp((int)Math.Round(BrightnessLevel), 0, 100);
        _ = Task.Run(() =>
        {
            var res = _displayService.SetBrightness(target);
            if (!res.Success)
                _mainViewModel.ShowStatus(res);
        });
    }

    partial void OnIsNightLightEnabledChanged(bool value)
    {
        if (_suppressNightLightSync)
            return;

        var res = _displayService.SetNightLight(value);
        _mainViewModel.ShowStatus(res);
        if (!res.Success)
        {
            _suppressNightLightSync = true;
            IsNightLightEnabled = !value;
            _suppressNightLightSync = false;
        }
    }

    partial void OnSelectedVpnProviderChanged(VpnEntry? value)
    {
        if (value is null) return;
        VpnTitle = value.Name;
        if (_suppressVpnSync) return;

        _suppressVpnSync = true;
        IsVpnEnabled = value.IsConnected;
        UpdateVpnStatusLabel(value, value.IsConnected);
        _suppressVpnSync = false;
    }

    partial void OnIsVpnEnabledChanged(bool value)
    {
        if (_suppressVpnSync || SelectedVpnProvider is null || IsVpnBusy)
            return;

        _ = ToggleVpnInternalAsync(SelectedVpnProvider, value);
    }

    private async Task ToggleVpnInternalAsync(VpnEntry entry, bool enable)
    {
        IsVpnBusy = true;
        VpnStatusText = enable
            ? Loc.Pick("Подключение…", "Connecting…")
            : Loc.Pick("Отключение…", "Disconnecting…");

        try
        {
            var res = await _vpnService.SetVpnEnabledAsync(entry, enable);
            _mainViewModel.ShowStatus(res);

            var snapshot = await Task.Run(() => _vpnService.GetSnapshot());
            _dispatcher.Enqueue(() => ApplyVpnSnapshot(snapshot, preferId: entry.Id));
        }
        finally
        {
            _dispatcher.Enqueue(() => IsVpnBusy = false);
        }
    }

    [RelayCommand]
    private void OpenSelectedVpnApp()
    {
        var res = _vpnService.OpenVpnApp(SelectedVpnProvider);
        if (!res.Success)
            _mainViewModel.ShowStatus(res);
    }

    [RelayCommand]
    public async Task RefreshAllAsync()
    {
        var (audio, brightness, nightLight, plans, telemetry, battery, formFactor, vpn) = await Task.Run(() => (
            _audioService.GetSnapshot(),
            _displayService.GetBrightness(),
            _displayService.GetNightLightState(),
            _powerService.GetPowerPlans(),
            _telemetryService.GetSnapshot(),
            _powerService.GetBatteryStatus(),
            _powerService.GetDeviceFormFactor(),
            _vpnService.GetSnapshot()));

        _dispatcher.Enqueue(() =>
        {
            ApplyAudioSnapshot(audio);
            ApplyBrightnessInfo(brightness);
            ApplyNightLightState(nightLight);
            ApplyPowerPlans(plans);
            ApplyTelemetry(telemetry);
            ApplyBatteryStatus(battery, formFactor);
            ApplyVpnSnapshot(vpn, preferId: SelectedVpnProvider?.Id);
        });
    }

    public void RefreshTelemetryOnly()
    {
        var snapshot = _telemetryService.GetSnapshot();
        var formFactor = _powerService.GetDeviceFormFactor();
        var battery = formFactor.HasBattery ? _powerService.GetBatteryStatus() : BatteryStatusInfo.DesktopNoBattery;
        _dispatcher.Enqueue(() =>
        {
            ApplyTelemetry(snapshot);
            ApplyBatteryStatus(battery, formFactor);
        });
    }

    private void ApplyBatteryStatus(BatteryStatusInfo battery, DeviceFormFactorInfo formFactor)
    {
        ShowBatterySection = formFactor.HasBattery;
        PowerSectionHeader = formFactor.HasBattery
            ? Loc.Pick("Батарея и питание", "Battery & power")
            : Loc.Pick("Схема питания Windows", "Windows power plan");
        HasBattery = formFactor.HasBattery;
        BatteryPercentValue = battery.ChargePercent;
        BatteryPercentText = battery.HasBattery ? $"{battery.ChargePercent}%" : Loc.Pick("Сеть", "AC");
        BatteryStatusText = battery.GetStatusSummary();
        IsEnergySaverOn = battery.IsEnergySaverOn;

        if (!battery.HasBattery)
        {
            BatteryGlyph = "\uE83E"; // Power plug / AC
        }
        else if (battery.IsCharging)
        {
            BatteryGlyph = "\uEA93"; // BatteryCharging
        }
        else if (battery.ChargePercent >= 90) BatteryGlyph = "\uE83F";
        else if (battery.ChargePercent >= 65) BatteryGlyph = "\uE85A";
        else if (battery.ChargePercent >= 40) BatteryGlyph = "\uE857";
        else if (battery.ChargePercent >= 20) BatteryGlyph = "\uE854";
        else BatteryGlyph = "\uE851"; // Low battery
    }

    [RelayCommand]
    private void ToggleMute()
    {
        var res = _audioService.ToggleMute();
        if (!res.Success)
        {
            _mainViewModel.ShowStatus(res);
            return;
        }

        IsMuted = !IsMuted;
        UpdateVolumeGlyph();
    }

    [RelayCommand]
    private async Task SelectAudioDeviceAsync(AudioDeviceInfo? device)
    {
        if (device is null || device.IsDefault)
            return;

        var res = await Task.Run(() => _audioService.SetDefaultOutputDevice(device.Id));
        _mainViewModel.ShowStatus(res);

        var updated = await Task.Run(() => _audioService.GetSnapshot());
        _dispatcher.Enqueue(() => ApplyAudioSnapshot(updated));
    }

    [RelayCommand]
    private async Task SelectPowerPlanAsync(string kindKey)
    {
        if (!Enum.TryParse<PowerPlanKind>(kindKey, ignoreCase: true, out var kind))
            return;

        var res = await Task.Run(() => _powerService.SetActivePowerPlan(kind));
        _mainViewModel.ShowStatus(res);

        var plans = await Task.Run(() => _powerService.GetPowerPlans());
        _dispatcher.Enqueue(() => ApplyPowerPlans(plans));
    }

    private void ApplyAudioSnapshot(AudioStateSnapshot snapshot)
    {
        _suppressAudioSync = true;
        try
        {
            IsAudioAvailable = snapshot.IsAvailable;
            AudioStatusMessage = snapshot.StatusMessage ?? string.Empty;
            VolumePercent = snapshot.VolumePercent;
            IsMuted = snapshot.IsMuted;
            UpdateVolumeGlyph();

            AudioDevices.Clear();
            foreach (var d in snapshot.OutputDevices)
                AudioDevices.Add(d);

            ActiveAudioDeviceName = snapshot.OutputDevices.FirstOrDefault(static d => d.IsDefault)?.Name
                                    ?? "Устройство не выбрано";
        }
        finally
        {
            _suppressAudioSync = false;
        }
    }

    private void ApplyBrightnessInfo(DisplayBrightnessInfo info)
    {
        _suppressBrightnessSync = true;
        try
        {
            IsBrightnessSupported = info.IsSupported;
            BrightnessLevel = info.Level;
            BrightnessSourceText = info.SourceDescription;
            BrightnessStatusMessage = info.StatusMessage ?? string.Empty;
        }
        finally
        {
            _suppressBrightnessSync = false;
        }
    }

    private void ApplyNightLightState(NightLightState state)
    {
        _suppressNightLightSync = true;
        try
        {
            IsNightLightSupported = state.IsSupported;
            IsNightLightEnabled = state.IsEnabled;
            NightLightStatusMessage = state.StatusMessage ?? string.Empty;
        }
        finally
        {
            _suppressNightLightSync = false;
        }
    }

    private void ApplyPowerPlans(IReadOnlyList<PowerPlanInfo> plans)
    {
        var active = plans.FirstOrDefault(static p => p.IsActive);
        IsPowerSaverActive = active?.Kind == PowerPlanKind.PowerSaver;
        IsBalancedActive = active?.Kind == PowerPlanKind.Balanced;
        IsHighPerformanceActive = active?.Kind == PowerPlanKind.HighPerformance;
        ActivePowerPlanName = active?.Name ?? "Не определена";
    }

    private void ApplyTelemetry(TelemetrySnapshot t)
    {
        CpuValue = t.CpuPercent;
        CpuText = $"{t.CpuPercent:0}%";

        string gb = Loc.Pick("ГБ", "GB");
        RamValue = t.RamPercent;
        RamText = $"{t.UsedRamGb:F1} / {t.TotalRamGb:F1} {gb}";
        RamSubtext = $"{t.RamPercent:0}%";

        DiskDriveLabel = $"{Loc.Pick("Диск", "Drive")} {t.SystemDriveName}";
        DiskFreeText = $"{t.DiskFreeGb:F1} {gb}";
        DiskSubtext = Loc.Pick($"свободно из {t.DiskTotalGb:0} {gb}", $"free of {t.DiskTotalGb:0} {gb}");
        DiskUsedValue = t.DiskUsedPercent;
    }

    private void ApplyVpnSnapshot(VpnStateSnapshot snapshot, string? preferId = null)
    {
        _suppressVpnSync = true;
        try
        {
            VpnProviders.Clear();
            foreach (var p in snapshot.Providers)
                VpnProviders.Add(p);

            HasVpnProviders = VpnProviders.Count > 0;
            HasMultipleVpnProviders = VpnProviders.Count > 1;
            NoVpnProviders = VpnProviders.Count == 0;

            if (!HasVpnProviders)
            {
                SelectedVpnProvider = null;
                VpnTitle = "VPN";
                IsVpnEnabled = false;
                VpnStatusText = snapshot.IsAnyVpnConnected
                    ? Loc.Pick($"Активен туннель: {snapshot.ActiveAdapterName}", $"Active tunnel: {snapshot.ActiveAdapterName}")
                    : Loc.Pick("VPN-приложения не найдены", "No VPN apps found");
                return;
            }

            var chosen = VpnProviders.FirstOrDefault(p => string.Equals(p.Id, preferId, StringComparison.OrdinalIgnoreCase))
                         ?? VpnProviders.FirstOrDefault(static p => p.IsConnected)
                         ?? VpnProviders[0];

            SelectedVpnProvider = chosen;
            VpnTitle = chosen.Name;
            bool connected = chosen.IsConnected || snapshot.IsAnyVpnConnected;
            IsVpnEnabled = connected;
            UpdateVpnStatusLabel(chosen, connected);
        }
        finally
        {
            _suppressVpnSync = false;
        }
    }

    private void UpdateVpnStatusLabel(VpnEntry entry, bool connected)
    {
        if (connected)
        {
            VpnStatusText = Loc.Pick("Подключено", "Connected");
        }
        else if (entry.SupportsDirectToggle)
        {
            VpnStatusText = Loc.Pick("Отключено • быстрое переключение", "Disconnected • quick toggle");
        }
        else
        {
            VpnStatusText = Loc.Pick("Отключено • откроет приложение", "Disconnected • opens app");
        }
    }

    private void UpdateVolumeGlyph()
    {
        if (IsMuted || VolumePercent <= 0)
            VolumeGlyph = "\uE74F"; // Mute
        else if (VolumePercent < 34)
            VolumeGlyph = "\uE993"; // Volume1
        else if (VolumePercent < 67)
            VolumeGlyph = "\uE994"; // Volume2
        else
            VolumeGlyph = "\uE995"; // Volume3
    }
}
