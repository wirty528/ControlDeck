using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class PowerService : IPowerService
{
    public const int LowBatterySleepThresholdPercent = 15;

    private readonly AppLogger _logger;
    private readonly ISettingsService? _settingsService;
    private readonly Func<BatteryStatusInfo> _batteryProvider;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();
    private Timer? _caffeineExpiryTimer;
    private ITimer? _lidBatteryGuardTimer;
    private CaffeineState _caffeineState = CaffeineState.Inactive;
    private LidKeepAwakeState _lidState = LidKeepAwakeState.Disabled;
    private uint? _savedLidAcAction;
    private uint? _savedLidDcAction;
    private bool _disposed;

    public CaffeineState CurrentCaffeineState
    {
        get
        {
            lock (_sync)
            {
                return _caffeineState;
            }
        }
    }

    public LidKeepAwakeState CurrentLidKeepAwakeState
    {
        get
        {
            lock (_sync)
            {
                return _lidState;
            }
        }
    }

    public event EventHandler<CaffeineState>? CaffeineStateChanged;
    public event EventHandler<LidKeepAwakeState>? LidKeepAwakeStateChanged;
    public event EventHandler<BatteryStatusInfo>? LowBatterySleepTriggered;

    public PowerService(
        AppLogger logger,
        ISettingsService? settingsService = null,
        Func<BatteryStatusInfo>? batteryProvider = null,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _settingsService = settingsService;
        _batteryProvider = batteryProvider ?? ReadSystemBatteryStatus;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public OperationResult ExecuteAction(PowerAction action)
    {
        try
        {
            _logger.Info(nameof(PowerService), $"Выполнение действия питания: {action}");

            switch (action)
            {
                case PowerAction.Lock:
                    if (!NativePowerMethods.LockWorkStation())
                        return FailFromLastWin32("Не удалось заблокировать экран");
                    return OperationResult.Ok("Экран заблокирован.");

                case PowerAction.SignOut:
                    if (!NativePowerMethods.ExitWindowsEx(
                            NativePowerMethods.EWX_LOGOFF,
                            NativePowerMethods.SHTDN_REASON_FLAG_PLANNED))
                    {
                        return FailFromLastWin32("Не удалось выполнить выход из системы");
                    }
                    return OperationResult.Ok("Выполняется выход из системы…");

                case PowerAction.Sleep:
                    if (!NativePowerMethods.SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false))
                        return FailFromLastWin32("Не удалось перевести компьютер в режим сна");
                    return OperationResult.Ok("Переход в режим сна…");

                case PowerAction.Hibernate:
                    if (!NativePowerMethods.SetSuspendState(hibernate: true, forceCritical: false, disableWakeEvent: false))
                        return FailFromLastWin32("Не удалось перейти в гибернацию (возможно, она отключена в системе)");
                    return OperationResult.Ok("Переход в режим гибернации…");

                case PowerAction.Shutdown:
                    EnsureShutdownPrivilege();
                    if (!NativePowerMethods.ExitWindowsEx(
                            NativePowerMethods.EWX_SHUTDOWN | NativePowerMethods.EWX_POWEROFF,
                            NativePowerMethods.SHTDN_REASON_FLAG_PLANNED))
                    {
                        return TryShutdownCliFallback("/s /t 0", "Выключение");
                    }
                    return OperationResult.Ok("Инициировано выключение компьютера…");

                case PowerAction.Restart:
                    EnsureShutdownPrivilege();
                    if (!NativePowerMethods.ExitWindowsEx(
                            NativePowerMethods.EWX_REBOOT,
                            NativePowerMethods.SHTDN_REASON_FLAG_PLANNED))
                    {
                        return TryShutdownCliFallback("/r /t 0", "Перезагрузка");
                    }
                    return OperationResult.Ok("Инициирована перезагрузка компьютера…");

                default:
                    return OperationResult.Fail("Неизвестное действие питания.");
            }
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(PowerService), $"Ошибка выполнения действия {action}.", ex);
            return OperationResult.Fail($"Ошибка действия «{action.ToDisplayName()}»: {ex.Message}", ex);
        }
    }

    public OperationResult SetCaffeine(CaffeineDuration duration)
    {
        CaffeineState newState;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _caffeineExpiryTimer?.Dispose();
            _caffeineExpiryTimer = null;

            uint flags = duration == CaffeineDuration.Off
                ? NativePowerMethods.ES_CONTINUOUS
                : NativePowerMethods.ES_CONTINUOUS
                  | NativePowerMethods.ES_SYSTEM_REQUIRED
                  | NativePowerMethods.ES_DISPLAY_REQUIRED;

            uint prev = NativePowerMethods.SetThreadExecutionState(flags);
            if (prev == 0)
            {
                var err = Marshal.GetLastWin32Error();
                _logger.Warning(nameof(PowerService), $"SetThreadExecutionState вернул 0 (Win32={err}).");
                return OperationResult.Fail("Не удалось обновить состояние предотвращения сна.");
            }

            DateTimeOffset? endsAt = duration switch
            {
                CaffeineDuration.OneHour => DateTimeOffset.Now.AddHours(1),
                CaffeineDuration.TwoHours => DateTimeOffset.Now.AddHours(2),
                _ => null
            };

            if (endsAt is not null)
            {
                var due = endsAt.Value - DateTimeOffset.Now;
                _caffeineExpiryTimer = new Timer(_ =>
                {
                    try
                    {
                        SetCaffeine(CaffeineDuration.Off);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning(nameof(PowerService), "Ошибка автоотключения Caffeine.", ex);
                    }
                }, null, due, Timeout.InfiniteTimeSpan);
            }

            _caffeineState = new CaffeineState(duration, endsAt);
            newState = _caffeineState;
        }

        _logger.Info(nameof(PowerService), $"Режим Caffeine изменён: {duration}");
        CaffeineStateChanged?.Invoke(this, newState);

        var msg = duration switch
        {
            CaffeineDuration.Off => Loc.Pick("Режим «Не спать» выключен.", "Keep-awake (Caffeine) disabled."),
            CaffeineDuration.OneHour => Loc.Pick("Экран и система не уснут в течение 1 часа.", "Display and PC will stay awake for 1 hour."),
            CaffeineDuration.TwoHours => Loc.Pick("Экран и система не уснут в течение 2 часов.", "Display and PC will stay awake for 2 hours."),
            CaffeineDuration.Indefinite => Loc.Pick("Режим «Не спать» включён бессрочно.", "Keep-awake (Caffeine) enabled indefinitely."),
            _ => string.Empty
        };

        return OperationResult.Ok(msg);
    }

    public DeviceFormFactorInfo GetDeviceFormFactor()
    {
        try
        {
            int role = NativePowerMethods.PowerDeterminePlatformRoleEx(NativePowerMethods.POWER_PLATFORM_ROLE_V2);
            bool lidPresent = false;
            bool upsPresent = false;

            var buf = new byte[128];
            if (NativePowerMethods.GetPwrCapabilities(buf))
            {
                lidPresent = buf[2] != 0;   // SYSTEM_POWER_CAPABILITIES.LidPresent
                upsPresent = buf[12] != 0;  // SYSTEM_POWER_CAPABILITIES.UpsPresent
            }

            bool hasBattery = GetBatteryStatus().HasBattery;
            return DeviceFormFactorInfo.Evaluate(role, lidPresent, hasBattery, upsPresent);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(PowerService), "Не удалось определить форм-фактор устройства (ПК/ноутбук).", ex);
            return DeviceFormFactorInfo.Desktop;
        }
    }

    public BatteryStatusInfo GetBatteryStatus()
    {
        try
        {
            return _batteryProvider();
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(PowerService), "Ошибка получения статуса батареи.", ex);
            return BatteryStatusInfo.DesktopNoBattery;
        }
    }

    public OperationResult SetKeepAwakeWithLidClosed(bool enabled)
    {
        LidKeepAwakeState newState;
        bool applySuccess;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (enabled)
            {
                if (!GetDeviceFormFactor().HasLid)
                {
                    return OperationResult.Fail("На этом компьютере нет крышки ноутбука.");
                }

                var activeGuid = GetActivePowerSchemeGuid();
                if (_savedLidAcAction is null || _savedLidDcAction is null)
                {
                    var currentSettings = _settingsService?.Current;
                    _savedLidAcAction = currentSettings?.SavedLidAcAction ?? ReadLidAction(activeGuid, isAc: true) ?? NativePowerMethods.LidActionSleep;
                    _savedLidDcAction = currentSettings?.SavedLidDcAction ?? ReadLidAction(activeGuid, isAc: false) ?? NativePowerMethods.LidActionSleep;

                    if (_settingsService is not null)
                    {
                        var copy = _settingsService.Current;
                        copy.SavedLidAcAction = _savedLidAcAction;
                        copy.SavedLidDcAction = _savedLidDcAction;
                        _settingsService.Save(copy);
                    }
                }

                applySuccess = WriteLidActions(activeGuid, NativePowerMethods.LidActionDoNothing, NativePowerMethods.LidActionDoNothing);
                if (!applySuccess)
                {
                    return OperationResult.Fail("Не удалось изменить действие при закрытии крышки (возможна блокировка прав или политик Windows).");
                }

                _lidBatteryGuardTimer?.Dispose();
                _lidBatteryGuardTimer = _timeProvider.CreateTimer(
                    OnBatteryGuardTick,
                    null,
                    TimeSpan.FromSeconds(30),
                    TimeSpan.FromSeconds(30));

                _lidState = new LidKeepAwakeState(
                    true,
                    LowBatterySleepThresholdPercent,
                    Loc.Pick(
                        $"Активно. При питании от батареи и заряде ≤ {LowBatterySleepThresholdPercent}% ноутбук автоматически уснёт.",
                        $"Active. On battery at ≤ {LowBatterySleepThresholdPercent}%, your laptop will automatically sleep."));
                newState = _lidState;
            }
            else
            {
                _lidBatteryGuardTimer?.Dispose();
                _lidBatteryGuardTimer = null;

                RestoreLidActionsUnlocked();
                _lidState = LidKeepAwakeState.Disabled;
                newState = _lidState;
                applySuccess = true;
            }
        }

        _logger.Info(nameof(PowerService), enabled
            ? "Включён режим «Не засыпать с опущенной крышкой» (защита батареи ≤ 15%)."
            : "Режим «Не засыпать с опущенной крышкой» выключен, стандартное действие восстановлено.");

        LidKeepAwakeStateChanged?.Invoke(this, newState);
        return OperationResult.Ok(enabled
            ? Loc.Pick(
                $"Ноутбук не уснёт при закрытии крышки (автосон на батарее при ≤ {LowBatterySleepThresholdPercent}%).",
                $"Laptop will stay awake with lid closed (auto-sleep on battery at ≤ {LowBatterySleepThresholdPercent}%).")
            : Loc.Pick("Стандартное поведение при закрытии крышки восстановлено.", "Default lid-close behavior restored."));
    }

    public static bool ShouldTriggerLowBatterySleep(BatteryStatusInfo status) =>
        status.HasBattery && !status.IsPluggedIn && status.ChargePercent <= LowBatterySleepThresholdPercent;

    private void OnBatteryGuardTick(object? _)
    {
        BatteryStatusInfo? triggerInfo = null;
        LidKeepAwakeState? disabledState = null;

        lock (_sync)
        {
            if (_disposed || !_lidState.IsEnabled)
                return;

            var status = GetBatteryStatus();
            if (!ShouldTriggerLowBatterySleep(status))
                return;

            _lidBatteryGuardTimer?.Dispose();
            _lidBatteryGuardTimer = null;
            RestoreLidActionsUnlocked();
            _lidState = LidKeepAwakeState.Disabled;
            disabledState = _lidState;
            triggerInfo = status;
        }

        if (disabledState is not null)
            LidKeepAwakeStateChanged?.Invoke(this, disabledState);

        if (triggerInfo is not null)
        {
            _logger.Warning(nameof(PowerService), $"Заряд батареи {triggerInfo.ChargePercent}% (≤ {LowBatterySleepThresholdPercent}%) от батареи — отключение режима крышки и переход в сон.");
            LowBatterySleepTriggered?.Invoke(this, triggerInfo);
            ExecuteAction(PowerAction.Sleep);
        }
    }

    private void RestoreLidActionsUnlocked()
    {
        var activeGuid = GetActivePowerSchemeGuid();
        uint restoreAc = _savedLidAcAction ?? _settingsService?.Current.SavedLidAcAction ?? NativePowerMethods.LidActionSleep;
        uint restoreDc = _savedLidDcAction ?? _settingsService?.Current.SavedLidDcAction ?? NativePowerMethods.LidActionSleep;

        if (activeGuid != Guid.Empty || restoreAc != NativePowerMethods.LidActionDoNothing || restoreDc != NativePowerMethods.LidActionDoNothing)
        {
            WriteLidActions(activeGuid, restoreAc, restoreDc);
        }

        _savedLidAcAction = null;
        _savedLidDcAction = null;

        if (_settingsService is not null &&
            (_settingsService.Current.SavedLidAcAction is not null || _settingsService.Current.SavedLidDcAction is not null))
        {
            var copy = _settingsService.Current;
            copy.SavedLidAcAction = null;
            copy.SavedLidDcAction = null;
            _settingsService.Save(copy);
        }
    }

    private uint? ReadLidAction(Guid schemeGuid, bool isAc)
    {
        if (schemeGuid == Guid.Empty)
            return null;

        var scheme = schemeGuid;
        var sub = NativePowerMethods.SubButtonsGuid;
        var setting = NativePowerMethods.LidActionGuid;

        uint status = isAc
            ? NativePowerMethods.PowerReadACValueIndex(0, ref scheme, ref sub, ref setting, out uint val)
            : NativePowerMethods.PowerReadDCValueIndex(0, ref scheme, ref sub, ref setting, out val);

        return status == NativePowerMethods.ERROR_SUCCESS ? val : null;
    }

    private bool WriteLidActions(Guid schemeGuid, uint acValue, uint dcValue)
    {
        try
        {
            if (schemeGuid != Guid.Empty)
            {
                var scheme = schemeGuid;
                var sub = NativePowerMethods.SubButtonsGuid;
                var setting = NativePowerMethods.LidActionGuid;

                uint r1 = NativePowerMethods.PowerWriteACValueIndex(0, ref scheme, ref sub, ref setting, acValue);
                uint r2 = NativePowerMethods.PowerWriteDCValueIndex(0, ref scheme, ref sub, ref setting, dcValue);
                uint r3 = NativePowerMethods.PowerSetActiveScheme(0, ref scheme);

                if (r1 == NativePowerMethods.ERROR_SUCCESS &&
                    r2 == NativePowerMethods.ERROR_SUCCESS &&
                    r3 == NativePowerMethods.ERROR_SUCCESS)
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(PowerService), "Ошибка PowerWrite*ValueIndex для LIDACTION, пробуем powercfg.", ex);
        }

        bool okAc = RunPowerCfg($"/setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION {acValue}");
        bool okDc = RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION {dcValue}");
        bool okSet = RunPowerCfg("/setactive SCHEME_CURRENT");
        return okAc && okDc && okSet;
    }

    private static BatteryStatusInfo ReadSystemBatteryStatus()
    {
        if (!NativePowerMethods.GetSystemPowerStatus(out var s))
            return BatteryStatusInfo.DesktopNoBattery;

        bool hasBattery = (s.BatteryFlag & 128) == 0 && s.BatteryLifePercent <= 100;
        if (!hasBattery)
            return BatteryStatusInfo.DesktopNoBattery;

        bool pluggedIn = s.ACLineStatus == 1;
        bool charging = (s.BatteryFlag & 8) != 0;
        bool energySaver = s.SystemStatusFlag == 1;
        TimeSpan? remaining = !pluggedIn && s.BatteryLifeTime != uint.MaxValue && s.BatteryLifeTime > 0
            ? TimeSpan.FromSeconds(s.BatteryLifeTime)
            : null;

        return new BatteryStatusInfo(
            HasBattery: true,
            ChargePercent: Math.Clamp((int)s.BatteryLifePercent, 0, 100),
            IsPluggedIn: pluggedIn,
            IsCharging: charging,
            IsEnergySaverOn: energySaver,
            EstimatedRemaining: remaining);
    }

    public IReadOnlyList<PowerPlanInfo> GetPowerPlans()
    {
        var result = new List<PowerPlanInfo>();
        Guid activeGuid = GetActivePowerSchemeGuid();

        try
        {
            uint index = 0;
            while (true)
            {
                uint bufferSize = (uint)Marshal.SizeOf<Guid>();
                nint buffer = Marshal.AllocHGlobal((int)bufferSize);
                try
                {
                    uint status = NativePowerMethods.PowerEnumerate(
                        0, 0, 0, NativePowerMethods.ACCESS_SCHEME, index, buffer, ref bufferSize);

                    if (status == NativePowerMethods.ERROR_NO_MORE_ITEMS)
                        break;

                    if (status != NativePowerMethods.ERROR_SUCCESS)
                        break;

                    var schemeGuid = Marshal.PtrToStructure<Guid>(buffer);
                    var kind = ClassifyScheme(schemeGuid);
                    var friendlyName = ReadSchemeFriendlyName(schemeGuid) ?? DefaultPlanName(kind, schemeGuid);

                    result.Add(new PowerPlanInfo(
                        schemeGuid,
                        friendlyName,
                        kind,
                        schemeGuid == activeGuid));
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }

                index++;
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(PowerService), "Не удалось перечислить схемы питания через powrprof.", ex);
        }

        // Guarantee standard 3 entries are visible in UI even on Modern Standby devices
        // (switching to one absent from enumeration will attempt powercfg /duplicatescheme fallback).
        EnsureStandardPlanPresent(result, NativePowerMethods.PowerSaverSchemeGuid, PowerPlanKind.PowerSaver, activeGuid);
        EnsureStandardPlanPresent(result, NativePowerMethods.BalancedSchemeGuid, PowerPlanKind.Balanced, activeGuid);
        EnsureStandardPlanPresent(result, NativePowerMethods.HighPerformanceSchemeGuid, PowerPlanKind.HighPerformance, activeGuid);

        return result
            .OrderBy(static p => p.Kind)
            .ThenBy(static p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public OperationResult SetActivePowerPlan(PowerPlanKind kind)
    {
        var targetGuid = kind switch
        {
            PowerPlanKind.PowerSaver => NativePowerMethods.PowerSaverSchemeGuid,
            PowerPlanKind.Balanced => NativePowerMethods.BalancedSchemeGuid,
            PowerPlanKind.HighPerformance => NativePowerMethods.HighPerformanceSchemeGuid,
            _ => Guid.Empty
        };

        if (targetGuid == Guid.Empty)
            return OperationResult.Fail("Неизвестная схема питания.");

        return SetActivePowerPlan(targetGuid);
    }

    public OperationResult SetActivePowerPlan(Guid schemeId)
    {
        try
        {
            var copy = schemeId;
            uint status = NativePowerMethods.PowerSetActiveScheme(0, ref copy);
            if (status == NativePowerMethods.ERROR_SUCCESS)
            {
                _logger.Info(nameof(PowerService), $"Активирована схема питания {schemeId}.");
                return OperationResult.Ok($"Схема питания переключена: {DefaultPlanName(ClassifyScheme(schemeId), schemeId)}.");
            }

            // Fallback via powercfg (also attempts duplicating missing standard scheme if needed)
            var cliOk = RunPowerCfg($"/setactive {schemeId:D}");
            if (!cliOk)
            {
                RunPowerCfg($"/duplicatescheme {schemeId:D}");
                cliOk = RunPowerCfg($"/setactive {schemeId:D}");
            }

            if (cliOk)
                return OperationResult.Ok($"Схема питания переключена: {DefaultPlanName(ClassifyScheme(schemeId), schemeId)}.");

            var msg = $"Не удалось переключить схему питания (код {status}). На устройствах с Modern Standby некоторые схемы могут быть ограничены системой.";
            _logger.Warning(nameof(PowerService), msg);
            return OperationResult.Fail(msg);
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(PowerService), "Ошибка переключения схемы питания.", ex);
            return OperationResult.Fail($"Ошибка смены схемы питания: {ex.Message}", ex);
        }
    }

    private void EnsureShutdownPrivilege()
    {
        if (!NativePowerMethods.OpenProcessToken(
                NativePowerMethods.GetCurrentProcess(),
                NativePowerMethods.TOKEN_ADJUST_PRIVILEGES | NativePowerMethods.TOKEN_QUERY,
                out var tokenHandle))
        {
            return;
        }

        using (tokenHandle)
        {
            if (!NativePowerMethods.LookupPrivilegeValue(null, NativePowerMethods.SE_SHUTDOWN_NAME, out var luid))
                return;

            var privileges = new NativePowerMethods.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = NativePowerMethods.SE_PRIVILEGE_ENABLED
            };

            NativePowerMethods.AdjustTokenPrivileges(tokenHandle, false, ref privileges, 0, 0, 0);
        }
    }

    private OperationResult TryShutdownCliFallback(string args, string label)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "shutdown.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (proc is not null)
                return OperationResult.Ok($"{label} инициировано.");
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(PowerService), $"Резервный вызов shutdown.exe {args} не удался.", ex);
        }

        return FailFromLastWin32($"Не удалось выполнить «{label}»");
    }

    private static Guid GetActivePowerSchemeGuid()
    {
        nint ptr = 0;
        try
        {
            if (NativePowerMethods.PowerGetActiveScheme(0, out ptr) == NativePowerMethods.ERROR_SUCCESS && ptr != 0)
            {
                return Marshal.PtrToStructure<Guid>(ptr);
            }
        }
        finally
        {
            if (ptr != 0)
                NativePowerMethods.LocalFree(ptr);
        }

        return Guid.Empty;
    }

    private static string? ReadSchemeFriendlyName(Guid schemeGuid)
    {
        uint bufferSize = 0;
        var guid = schemeGuid;
        _ = NativePowerMethods.PowerReadFriendlyName(0, ref guid, 0, 0, 0, ref bufferSize);
        if (bufferSize == 0 || bufferSize > 4096)
            return null;

        nint buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            if (NativePowerMethods.PowerReadFriendlyName(0, ref guid, 0, 0, buffer, ref bufferSize) == NativePowerMethods.ERROR_SUCCESS)
            {
                return Marshal.PtrToStringUni(buffer);
            }

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static PowerPlanKind ClassifyScheme(Guid guid)
    {
        if (guid == NativePowerMethods.PowerSaverSchemeGuid) return PowerPlanKind.PowerSaver;
        if (guid == NativePowerMethods.BalancedSchemeGuid) return PowerPlanKind.Balanced;
        if (guid == NativePowerMethods.HighPerformanceSchemeGuid) return PowerPlanKind.HighPerformance;
        return PowerPlanKind.Other;
    }

    private static string DefaultPlanName(PowerPlanKind kind, Guid guid) => kind switch
    {
        PowerPlanKind.PowerSaver => Loc.Pick("Экономия энергии", "Power saver"),
        PowerPlanKind.Balanced => Loc.Pick("Сбалансированная", "Balanced"),
        PowerPlanKind.HighPerformance => Loc.Pick("Высокая производительность", "High performance"),
        _ => guid.ToString("D")
    };

    private static void EnsureStandardPlanPresent(List<PowerPlanInfo> list, Guid guid, PowerPlanKind kind, Guid activeGuid)
    {
        if (list.All(p => p.Kind != kind))
        {
            list.Add(new PowerPlanInfo(guid, DefaultPlanName(kind, guid), kind, guid == activeGuid));
        }
    }

    private bool RunPowerCfg(string arguments)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "powercfg.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (proc is null) return false;
            proc.WaitForExit(3000);
            return proc.ExitCode == 0;
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(PowerService), $"Ошибка вызова powercfg {arguments}.", ex);
            return false;
        }
    }

    private OperationResult FailFromLastWin32(string prefix)
    {
        int code = Marshal.GetLastWin32Error();
        var ex = new Win32Exception(code);
        _logger.Error(nameof(PowerService), $"{prefix} (Win32={code}).", ex);
        return OperationResult.Fail($"{prefix}: {ex.Message}", ex);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _caffeineExpiryTimer?.Dispose();
            _caffeineExpiryTimer = null;

            _lidBatteryGuardTimer?.Dispose();
            _lidBatteryGuardTimer = null;

            if (_lidState.IsEnabled)
            {
                RestoreLidActionsUnlocked();
                _lidState = LidKeepAwakeState.Disabled;
            }

            if (_caffeineState.IsActive)
            {
                NativePowerMethods.SetThreadExecutionState(NativePowerMethods.ES_CONTINUOUS);
                _caffeineState = CaffeineState.Inactive;
            }
        }
    }
}
