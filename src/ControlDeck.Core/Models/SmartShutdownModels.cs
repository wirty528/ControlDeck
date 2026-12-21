using ControlDeck.Core.Localization;

namespace ControlDeck.Core.Models;

public enum ActivityCategory
{
    Downloading = 0,
    RenderingOrProcessing = 1,
    FileTransferOrArchive = 2
}

public static class ActivityCategoryExtensions
{
    public static string ToDisplayName(this ActivityCategory category) => category switch
    {
        ActivityCategory.Downloading => Loc.Pick("Загрузка", "Download"),
        ActivityCategory.RenderingOrProcessing => Loc.Pick("Рендеринг / обработка", "Rendering / processing"),
        ActivityCategory.FileTransferOrArchive => Loc.Pick("Копирование / архивация", "File transfer / archiving"),
        _ => Loc.Pick("Активная задача", "Active task")
    };
}

public sealed record DetectedActivity(
    int ProcessId,
    string ProcessName,
    string DisplayTitle,
    ActivityCategory Category,
    double CpuPercent,
    double DiskWriteMBps,
    double NetworkRxMBps,
    string? TrackedFilePath,
    string ReasonSummary,
    bool IsCompleted = false,
    IReadOnlyList<int>? RelatedProcessIds = null);

public enum SmartShutdownPhase
{
    Idle = 0,
    Scanning = 1,
    AwaitingConfirmation = 2,
    NotFound = 3,
    Monitoring = 4,
    WarningCountdown = 5
}

public sealed record SmartShutdownState(
    SmartShutdownPhase Phase,
    PowerAction TargetAction,
    IReadOnlyList<DetectedActivity> Activities,
    string StatusDetail,
    int WarningSecondsRemaining,
    int IdleConfirmSeconds,
    int IdleConfirmThresholdSeconds)
{
    public bool IsArmed => Phase is SmartShutdownPhase.Monitoring or SmartShutdownPhase.WarningCountdown;

    public static SmartShutdownState Idle(PowerAction targetAction = PowerAction.Shutdown) => new(
        SmartShutdownPhase.Idle,
        targetAction,
        [],
        Loc.Pick(
            "Найдёт активную загрузку или рендеринг и выполнит действие после их окончания.",
            "Finds active downloads or rendering and runs the action once finished."),
        0,
        0,
        20);
}
