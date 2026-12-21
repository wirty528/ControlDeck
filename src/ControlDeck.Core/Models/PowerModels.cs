using ControlDeck.Core.Localization;

namespace ControlDeck.Core.Models;

public enum PowerAction
{
    Shutdown = 0,
    Restart = 1,
    Sleep = 2,
    Hibernate = 3,
    SignOut = 4,
    Lock = 5
}

public static class PowerActionExtensions
{
    public static string ToDisplayName(this PowerAction action) => action switch
    {
        PowerAction.Shutdown => Loc.Pick("Выключение", "Shut down"),
        PowerAction.Restart => Loc.Pick("Перезагрузка", "Restart"),
        PowerAction.Sleep => Loc.Pick("Сон", "Sleep"),
        PowerAction.Hibernate => Loc.Pick("Гибернация", "Hibernate"),
        PowerAction.SignOut => Loc.Pick("Выход из системы", "Sign out"),
        PowerAction.Lock => Loc.Pick("Блокировка экрана", "Lock screen"),
        _ => action.ToString()
    };

    public static bool RequiresConfirmation(this PowerAction action) =>
        action is PowerAction.Shutdown or PowerAction.Restart;
}

public sealed record PowerTimerState(
    bool IsActive,
    PowerAction Action,
    TimeSpan Remaining,
    DateTimeOffset? EndsAt,
    bool WarningSent)
{
    public static PowerTimerState Inactive { get; } = new(false, PowerAction.Shutdown, TimeSpan.Zero, null, false);

    public string FormatRemaining()
    {
        if (!IsActive || Remaining <= TimeSpan.Zero)
            return "00:00";

        return Remaining.TotalHours >= 1
            ? $"{(int)Remaining.TotalHours:D2}:{Remaining.Minutes:D2}:{Remaining.Seconds:D2}"
            : $"{Remaining.Minutes:D2}:{Remaining.Seconds:D2}";
    }
}

public enum CaffeineDuration
{
    Off = 0,
    OneHour = 1,
    TwoHours = 2,
    Indefinite = 3
}

public sealed record CaffeineState(
    CaffeineDuration Mode,
    DateTimeOffset? EndsAt)
{
    public bool IsActive => Mode != CaffeineDuration.Off;

    public TimeSpan? GetRemaining(DateTimeOffset now)
    {
        if (!IsActive || EndsAt is null)
            return null;

        var diff = EndsAt.Value - now;
        return diff > TimeSpan.Zero ? diff : TimeSpan.Zero;
    }

    public static CaffeineState Inactive { get; } = new(CaffeineDuration.Off, null);
}

public enum PowerPlanKind
{
    PowerSaver = 0,
    Balanced = 1,
    HighPerformance = 2,
    Other = 3
}

public sealed record PowerPlanInfo(
    Guid Id,
    string Name,
    PowerPlanKind Kind,
    bool IsActive);

public sealed record BatteryStatusInfo(
    bool HasBattery,
    int ChargePercent,
    bool IsPluggedIn,
    bool IsCharging,
    bool IsEnergySaverOn,
    TimeSpan? EstimatedRemaining)
{
    public static BatteryStatusInfo DesktopNoBattery { get; } =
        new(false, 100, true, false, false, null);

    public string GetStatusSummary()
    {
        if (!HasBattery)
            return Loc.Pick("Питание от сети", "Plugged in (AC)");

        var mode = IsPluggedIn
            ? (IsCharging ? Loc.Pick("Зарядка", "Charging") : Loc.Pick("От сети", "Plugged in"))
            : Loc.Pick("От батареи", "On battery");

        if (!IsPluggedIn && EstimatedRemaining is { TotalMinutes: >= 1 } rem)
        {
            var timeStr = rem.TotalHours >= 1
                ? Loc.Pick($"~{(int)rem.TotalHours} ч {rem.Minutes} мин", $"~{(int)rem.TotalHours}h {rem.Minutes}m")
                : Loc.Pick($"~{rem.Minutes} мин", $"~{rem.Minutes}m");
            return $"{mode} • {timeStr}";
        }

        return IsEnergySaverOn ? $"{mode} • {Loc.Pick("Экономия энергии", "Energy saver")}" : mode;
    }
}

public sealed record LidKeepAwakeState(
    bool IsEnabled,
    int LowBatterySleepThresholdPercent,
    string Description)
{
    public static LidKeepAwakeState Disabled => new(
        false,
        15,
        Loc.Pick(
            "При питании от батареи и заряде ≤ 15% ноутбук автоматически уснёт для защиты от разряда.",
            "On battery at ≤ 15%, your laptop will automatically sleep to prevent draining."));
}

public sealed record DeviceFormFactorInfo(
    bool IsLaptop,
    bool HasLid,
    bool HasBattery)
{
    public static DeviceFormFactorInfo Desktop { get; } = new(false, false, false);

    public static DeviceFormFactorInfo Evaluate(
        int platformRole,
        bool lidPresent,
        bool hasBattery,
        bool upsPresent)
    {
        bool isMobileOrSlate = platformRole is 2 or 8; // PlatformRoleMobile or PlatformRoleSlate
        bool isLaptop = isMobileOrSlate || lidPresent;
        bool showBattery = hasBattery && !upsPresent && (isLaptop || platformRole == 0);
        return new DeviceFormFactorInfo(isLaptop, lidPresent, showBattery);
    }
}
