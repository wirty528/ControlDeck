using ControlDeck.Core.Models;

namespace ControlDeck.Core.Services.Interfaces;

public interface ISettingsService
{
    AppSettings Current { get; }
    string SettingsFilePath { get; }
    event EventHandler<AppSettings>? SettingsChanged;

    AppSettings Load();
    OperationResult Save(AppSettings settings);
    OperationResult AddToWhitelist(string processName);
    OperationResult RemoveFromWhitelist(string processName);
    bool IsWhitelisted(string processName);
    OperationResult SetStartWithWindows(bool enabled, string executablePath);
}

public interface IPowerService : IDisposable
{
    CaffeineState CurrentCaffeineState { get; }
    LidKeepAwakeState CurrentLidKeepAwakeState { get; }
    event EventHandler<CaffeineState>? CaffeineStateChanged;
    event EventHandler<LidKeepAwakeState>? LidKeepAwakeStateChanged;
    event EventHandler<BatteryStatusInfo>? LowBatterySleepTriggered;

    OperationResult ExecuteAction(PowerAction action);
    OperationResult SetCaffeine(CaffeineDuration duration);
    DeviceFormFactorInfo GetDeviceFormFactor();
    BatteryStatusInfo GetBatteryStatus();
    OperationResult SetKeepAwakeWithLidClosed(bool enabled);
    IReadOnlyList<PowerPlanInfo> GetPowerPlans();
    OperationResult SetActivePowerPlan(PowerPlanKind kind);
    OperationResult SetActivePowerPlan(Guid schemeId);
}

public interface ITimerService : IDisposable
{
    PowerTimerState CurrentState { get; }
    event EventHandler<PowerTimerState>? StateChanged;
    event EventHandler<PowerTimerState>? OneMinuteWarning;
    event EventHandler<OperationResult>? TimerExecuted;

    OperationResult Start(PowerAction action, TimeSpan duration);
    OperationResult Extend(TimeSpan additionalTime);
    OperationResult Cancel();
}

public interface IWindowManagerService
{
    IReadOnlyList<WindowEntry> GetOpenUserWindows(nint excludeWindowHandle = 0);
    Task<SoftCloseResult> SoftCloseAllWindowsAsync(
        nint excludeWindowHandle,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default);
    int MinimizeAllWindowsExcept(nint excludeWindowHandle);
    OperationResult ForceTerminateProcess(int processId, string? displayName = null);
    Task<OperationResult> RestartExplorerAsync(CancellationToken cancellationToken = default);
}

public interface IProcessMonitorService
{
    bool IsProtectedProcess(int processId, string processName, out string? reason);
    Task<IReadOnlyList<ProcessInfoEntry>> GetTopProcessesAsync(
        ProcessSortMode sortMode,
        int count = 10,
        CancellationToken cancellationToken = default);
    OperationResult TerminateProcess(int processId, string processName);
}

public interface IAudioService
{
    AudioStateSnapshot GetSnapshot();
    OperationResult SetVolume(int volumePercent);
    OperationResult SetMute(bool muted);
    OperationResult ToggleMute();
    OperationResult SetDefaultOutputDevice(string deviceId);
    OperationResult SetMicrophoneVolume(int volumePercent);
    OperationResult SetMicrophoneMute(bool muted);
    OperationResult ToggleMicrophoneMute();
    OperationResult SetDefaultInputDevice(string deviceId);
}

public interface IDisplayService
{
    DisplayBrightnessInfo GetBrightness();
    OperationResult SetBrightness(int level);
    NightLightState GetNightLightState();
    OperationResult SetNightLight(bool enabled);
}

public interface ITelemetryService
{
    TelemetrySnapshot GetSnapshot();
}

public interface IVpnService
{
    VpnStateSnapshot GetSnapshot();
    Task<OperationResult> SetVpnEnabledAsync(VpnEntry entry, bool enable, CancellationToken cancellationToken = default);
    OperationResult OpenVpnApp(VpnEntry? entry);
}

public interface INetworkRepairService
{
    Task<OperationResult> RepairNetworkAsync(CancellationToken cancellationToken = default);
}

public interface IWorkspaceMapService
{
    WorkspaceMapSnapshot GetSnapshot(nint excludeWindowHandle);
    OperationResult MoveWindow(nint handle, int targetLeft, int targetTop);
    OperationResult SetWindowBounds(nint handle, int targetLeft, int targetTop, int targetWidth, int targetHeight);
    OperationResult MaximizeWindowOnMonitor(nint handle, DisplayMonitorInfo monitor);
    OperationResult CloseWindow(nint handle);
    OperationResult FocusWindow(nint handle);
}

public interface ISystemProfileService
{
    Task<SystemProfileInfo> DetectProfileAsync(CancellationToken cancellationToken = default);
}

public interface IUpdateService : IDisposable
{
    string CurrentVersion { get; }
    UpdateReleaseInfo? AvailableUpdate { get; }
    event EventHandler<UpdateReleaseInfo>? UpdateAvailable;

    void StartBackgroundChecks();
    Task<UpdateCheckResult> CheckForUpdatesAsync(bool manualCheck = false, CancellationToken cancellationToken = default);
    Task<OperationResult> DownloadAndApplyUpdateAsync(
        UpdateReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
    void SnoozeUntilTomorrow();
    void SkipVersion(string tagName);
}

public interface ISmartShutdownService : IDisposable
{
    SmartShutdownState CurrentState { get; }
    event EventHandler<SmartShutdownState>? StateChanged;
    event EventHandler<SmartShutdownState>? FinalWarningStarted;
    event EventHandler<OperationResult>? ActionExecuted;

    Task<SmartShutdownState> ScanForActiveTasksAsync(
        PowerAction targetAction,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DetectedActivity>> ProbeActiveTasksQuietlyAsync(
        CancellationToken cancellationToken = default);

    OperationResult ConfirmAndStartMonitoring(
        PowerAction targetAction,
        IReadOnlyList<DetectedActivity> selectedActivities);

    OperationResult Cancel();
}

public interface IResourceOptimizationService : IDisposable
{
    bool IsEcoModeActive { get; }
    string? ActiveDemandingAppName { get; }
    event EventHandler<bool>? EcoModeChanged;

    void Start();
    void OnAppHiddenToTray();
    void OnAppShown();
    void TrimMemoryFootprint();
}

public interface ILateNightWatcherService : IDisposable
{
    event EventHandler<IReadOnlyList<DetectedActivity>>? LateNightActivityDetected;

    void Start();
    void DeclineForCooldown();
    void DisablePermanently();
    Task<bool> EvaluateOnceAsync(CancellationToken cancellationToken = default);
}
