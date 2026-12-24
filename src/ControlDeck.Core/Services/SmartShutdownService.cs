using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class SmartShutdownService : ISmartShutdownService
{
    public const int DefaultWarningSeconds = 30;
    public const int DefaultIdleConfirmSeconds = 30;
    public const int DownloadIdleConfirmSeconds = 60;
    public const int ExitedProcessConfirmSeconds = 8;
    private const string SteamMarkerPrefix = "steam:";
    private const string ExplorerCopyMarker = "explorer:copy";

    private static readonly HashSet<string> KnownDedicatedDownloadProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "qbittorrent", "utorrent", "bittorrent", "transmission-qt", "deluge",
        "steam", "epicgameslauncher", "battlenet",
        "eadesktop", "galaxyclient", "ubisoftconnect", "riotclientservices",
        "idman", "aria2c", "wget", "curl", "winget", "fdm",
        "jdownloader2", "megasync"
    };

    private static readonly HashSet<string> KnownBrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "browser", "opera", "brave", "vivaldi", "telegram"
    };

    private static readonly HashSet<string> KnownRenderProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "resolve", "davinciresolve", "adobe premiere pro", "afterfx", "adobe media encoder",
        "blender", "fl64", "fl", "ableton live", "cubase", "reaper", "studio one",
        "ffmpeg", "handbrake", "handbrakecli", "x264", "x265",
        "vegas", "cinema 4d", "houdini", "maya", "3dsmax", "unrealeditor", "unity",
        "topaz video ai", "lightroom", "photoshop", "msbuild", "dotnet", "cargo", "rustc", "cl", "clang"
    };

    private static readonly HashSet<string> KnownMediaOrChatProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "spotify", "yandexmusic", "yandex music", "aimp", "foobar2000", "musicbee", "itunes",
        "vlc", "mpc-hc64", "mpc-hc", "potplayermini64", "potplayer", "mpv",
        "discord", "teamspeak", "ts3client_win64", "vkcalls", "zoom", "skype"
    };

    private static readonly HashSet<string> KnownArchiveOrTransferProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "7z", "7zg", "7zfm", "winrar", "rar", "robocopy", "teracopy", "totalcmd64", "filezilla"
    };

    private readonly ISmartShutdownProbe _probe;
    private readonly IPowerService _powerService;
    private readonly IProcessMonitorService _processMonitor;
    private readonly AppLogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _scanSampleDelay;
    private readonly int _idleConfirmThresholdSeconds;
    private readonly bool _hasCustomIdleThreshold;
    private readonly int _warningDurationSeconds;

    private readonly Lock _sync = new();
    private SmartShutdownState _state = SmartShutdownState.Idle();
    private ITimer? _monitorTimer;
    private ITimer? _warningTimer;
    private IReadOnlyDictionary<int, ProcessActivitySample>? _lastSamples;
    private ulong _lastNetBytes;
    private DateTimeOffset _lastSampleAt;
    private Dictionary<string, (long Length, DateTime LastWriteUtc)> _lastFileStates = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public SmartShutdownState CurrentState
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public event EventHandler<SmartShutdownState>? StateChanged;
    public event EventHandler<SmartShutdownState>? FinalWarningStarted;
    public event EventHandler<OperationResult>? ActionExecuted;

    public SmartShutdownService(
        ISmartShutdownProbe probe,
        IPowerService powerService,
        IProcessMonitorService processMonitor,
        AppLogger logger,
        TimeProvider? timeProvider = null,
        TimeSpan? scanSampleDelay = null,
        int? idleConfirmThresholdSeconds = null,
        int warningDurationSeconds = DefaultWarningSeconds)
    {
        _probe = probe;
        _powerService = powerService;
        _processMonitor = processMonitor;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _scanSampleDelay = scanSampleDelay ?? TimeSpan.FromMilliseconds(2500);
        _hasCustomIdleThreshold = idleConfirmThresholdSeconds.HasValue;
        _idleConfirmThresholdSeconds = Math.Max(4, idleConfirmThresholdSeconds ?? DefaultIdleConfirmSeconds);
        _warningDurationSeconds = Math.Max(5, warningDurationSeconds);
    }

    public async Task<SmartShutdownState> ScanForActiveTasksAsync(
        PowerAction targetAction,
        CancellationToken cancellationToken = default)
    {
        StopTimersAndKeepAwake();

        SetState(new SmartShutdownState(
            SmartShutdownPhase.Scanning,
            targetAction,
            [],
            "Поиск активных загрузок, рендеринга и тяжёлых задач…",
            0,
            0,
            _idleConfirmThresholdSeconds));

        try
        {
            var firstProcs = _probe.CaptureProcessSamples(includeExecutableInfo: false);
            ulong firstNet = _probe.GetSystemNetworkBytesReceived();
            var firstFiles = _probe.ScanActiveDownloadFiles();
            var firstTime = _timeProvider.GetUtcNow();

            if (_scanSampleDelay > TimeSpan.Zero)
            {
                await Task.Delay(_scanSampleDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }

            var secondProcs = _probe.CaptureProcessSamples(includeExecutableInfo: true);
            ulong secondNet = _probe.GetSystemNetworkBytesReceived();
            var secondFiles = _probe.ScanActiveDownloadFiles();
            var secondTime = _timeProvider.GetUtcNow();

            double elapsedSec = Math.Max(0.25, (secondTime - firstTime).TotalSeconds);
            double systemNetRxMBps = secondNet >= firstNet
                ? (secondNet - firstNet) / (1024.0 * 1024.0 * elapsedSec)
                : 0.0;

            var detected = AnalyzeCandidates(
                firstProcs,
                secondProcs,
                firstFiles,
                secondFiles,
                elapsedSec,
                systemNetRxMBps);

            lock (_sync)
            {
                _lastSamples = secondProcs;
                _lastNetBytes = secondNet;
                _lastSampleAt = secondTime;
                _lastFileStates = secondFiles.ToDictionary(
                    static f => f.FullPath,
                    static f => (f.LengthBytes, f.LastWriteUtc),
                    StringComparer.OrdinalIgnoreCase);
            }

            SmartShutdownState next;
            if (detected.Count > 0)
            {
                _logger.Info(nameof(SmartShutdownService), $"Обнаружено активных задач: {detected.Count} ({string.Join(", ", detected.Select(static d => d.ProcessName))}).");
                next = new SmartShutdownState(
                    SmartShutdownPhase.AwaitingConfirmation,
                    targetAction,
                    detected,
                    Loc.Pick("Проверьте найденные процессы. Если всё верно — подтвердите запуск.", "Review detected tasks. Confirm to start monitoring."),
                    0,
                    0,
                    _idleConfirmThresholdSeconds);
            }
            else
            {
                _logger.Info(nameof(SmartShutdownService), "Активные загрузки или процессы обработки не обнаружены.");
                next = new SmartShutdownState(
                    SmartShutdownPhase.NotFound,
                    targetAction,
                    [],
                    Loc.Pick("Активных процессов загрузки или рендеринга не найдено.", "No active downloads or rendering tasks found."),
                    0,
                    0,
                    _idleConfirmThresholdSeconds);
            }

            SetState(next);
            return next;
        }
        catch (OperationCanceledException)
        {
            var idle = SmartShutdownState.Idle(targetAction);
            SetState(idle);
            return idle;
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(SmartShutdownService), "Ошибка сканирования активных процессов.", ex);
            var notFound = new SmartShutdownState(
                SmartShutdownPhase.NotFound,
                targetAction,
                [],
                $"Не удалось завершить поиск: {ex.Message}",
                0,
                0,
                _idleConfirmThresholdSeconds);
            SetState(notFound);
            return notFound;
        }
    }

    public async Task<IReadOnlyList<DetectedActivity>> ProbeActiveTasksQuietlyAsync(
        CancellationToken cancellationToken = default)
    {
        var firstProcs = _probe.CaptureProcessSamples(includeExecutableInfo: false);
        ulong firstNet = _probe.GetSystemNetworkBytesReceived();
        var firstFiles = _probe.ScanActiveDownloadFiles();
        var firstTime = _timeProvider.GetUtcNow();

        if (_scanSampleDelay > TimeSpan.Zero)
        {
            await Task.Delay(_scanSampleDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        var secondProcs = _probe.CaptureProcessSamples(includeExecutableInfo: true);
        ulong secondNet = _probe.GetSystemNetworkBytesReceived();
        var secondFiles = _probe.ScanActiveDownloadFiles();
        var secondTime = _timeProvider.GetUtcNow();

        double elapsedSec = Math.Max(0.25, (secondTime - firstTime).TotalSeconds);
        double systemNetRxMBps = secondNet >= firstNet
            ? (secondNet - firstNet) / (1024.0 * 1024.0 * elapsedSec)
            : 0.0;

        return AnalyzeCandidates(
            firstProcs,
            secondProcs,
            firstFiles,
            secondFiles,
            elapsedSec,
            systemNetRxMBps);
    }

    public OperationResult ConfirmAndStartMonitoring(
        PowerAction targetAction,
        IReadOnlyList<DetectedActivity> selectedActivities)
    {
        if (selectedActivities is null || selectedActivities.Count == 0)
            return OperationResult.Fail("Выберите хотя бы один процесс для отслеживания.");

        SmartShutdownState armedState;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _monitorTimer?.Dispose();
            _warningTimer?.Dispose();
            _warningTimer = null;

            _lastSamples = _probe.CaptureProcessSamples();
            _lastNetBytes = _probe.GetSystemNetworkBytesReceived();
            _lastSampleAt = _timeProvider.GetUtcNow();

            _probe.SetSystemKeepAwake(true);

            armedState = new SmartShutdownState(
                SmartShutdownPhase.Monitoring,
                targetAction,
                selectedActivities.ToList(),
                Loc.Pick(
                    $"Отслеживание запущено. После завершения выполнится: {targetAction.ToDisplayName()}.",
                    $"Monitoring active. Will run {targetAction.ToDisplayName()} when complete."),
                0,
                0,
                _idleConfirmThresholdSeconds);

            _state = armedState;
            _monitorTimer = _timeProvider.CreateTimer(OnMonitorTick, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        }

        _logger.Info(nameof(SmartShutdownService), $"Запущено умное выключение ({targetAction}) для {selectedActivities.Count} задач(и).");
        StateChanged?.Invoke(this, armedState);
        return OperationResult.Ok("Умное выключение активно. Остальные окна свёрнуты.");
    }

    public OperationResult Cancel()
    {
        PowerAction prevAction;
        lock (_sync)
        {
            prevAction = _state.TargetAction;
            StopTimersAndKeepAwakeUnlocked();
            _state = SmartShutdownState.Idle(prevAction);
        }

        _logger.Info(nameof(SmartShutdownService), "Сценарий умного выключения отменён.");
        StateChanged?.Invoke(this, CurrentState);
        return OperationResult.Ok(Loc.Pick("Умное выключение отменено.", "Smart shutdown cancelled."));
    }

    private List<DetectedActivity> AnalyzeCandidates(
        IReadOnlyDictionary<int, ProcessActivitySample> firstProcs,
        IReadOnlyDictionary<int, ProcessActivitySample> secondProcs,
        IReadOnlyList<DownloadFileSnapshot> firstFiles,
        IReadOnlyList<DownloadFileSnapshot> secondFiles,
        double elapsedSec,
        double systemNetRxMBps)
    {
        var results = new List<DetectedActivity>();
        int cpuCount = Math.Max(1, Environment.ProcessorCount);

        var firstFilesByPath = firstFiles.ToDictionary(static f => f.FullPath, StringComparer.OrdinalIgnoreCase);
        var activeDownloadFiles = new List<DownloadFileSnapshot>();
        var recentCutoff = DateTime.UtcNow.AddSeconds(-30);

        foreach (var file in secondFiles)
        {
            bool grew = firstFilesByPath.TryGetValue(file.FullPath, out var prev) &&
                        (file.LengthBytes > prev.LengthBytes || file.LastWriteUtc > prev.LastWriteUtc);
            bool veryRecent = file.LastWriteUtc >= recentCutoff;
            if (grew || veryRecent)
                activeDownloadFiles.Add(file);
        }

        var matchedFilePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Golden Provider 1: Steam appmanifest_*.acf (exact download / unpacking / patching on all drives)
        var steamDownloads = _probe.ScanSteamDownloads();
        foreach (var steam in steamDownloads)
        {
            string phaseText = steam.IsStagingOrPatching
                ? Loc.Pick($"Распаковка / установка ({steam.ProgressPercent}%)", $"Unpacking / patching ({steam.ProgressPercent}%)")
                : Loc.Pick($"Загрузка Steam ({steam.ProgressPercent}%)", $"Steam download ({steam.ProgressPercent}%)");

            results.Add(new DetectedActivity(
                ProcessId: 0,
                ProcessName: "Steam",
                DisplayTitle: $"Steam — {steam.Name}",
                Category: ActivityCategory.Downloading,
                CpuPercent: 0,
                DiskWriteMBps: 0,
                NetworkRxMBps: Math.Round(systemNetRxMBps, 2),
                TrackedFilePath: $"{SteamMarkerPrefix}{steam.AppId}",
                ReasonSummary: phaseText));
        }

        // Golden Provider 2: Native Windows 11 Explorer copy/move windows (OperationStatusWindow)
        var explorerTransfers = _probe.ScanExplorerTransfers();
        foreach (var transfer in explorerTransfers)
        {
            string summary = transfer.ProgressPercent.HasValue
                ? Loc.Pick($"Копирование файлов ({transfer.ProgressPercent.Value:0}%)", $"File copy ({transfer.ProgressPercent.Value:0}%)")
                : Loc.Pick("Копирование файлов в Проводнике", "Windows Explorer file copy");

            results.Add(new DetectedActivity(
                ProcessId: 0,
                ProcessName: "Explorer",
                DisplayTitle: transfer.Title,
                Category: ActivityCategory.FileTransferOrArchive,
                CpuPercent: 0,
                DiskWriteMBps: 0,
                NetworkRxMBps: 0,
                TrackedFilePath: ExplorerCopyMarker,
                ReasonSummary: summary));
        }

        foreach (var (pid, curr) in secondProcs)
        {
            if (_processMonitor.IsProtectedProcess(pid, curr.ProcessName, out _))
                continue;

            // Never classify running games as rendering/downloading (even during shader compile or autosave).
            if (ResourceOptimizationService.IsKnownOrHeuristicGame(curr.ProcessName, curr.ExecutablePath, curr.WorkingSetBytes))
                continue;

            firstProcs.TryGetValue(pid, out var prev);

            double cpuPercent = 0;
            double writeMBps = 0;
            double readMBps = 0;
            if (prev is not null)
            {
                double cpuDeltaMs = (curr.TotalCpuTime - prev.TotalCpuTime).TotalMilliseconds;
                if (cpuDeltaMs > 0)
                    cpuPercent = Math.Clamp((cpuDeltaMs / (elapsedSec * 1000.0 * cpuCount)) * 100.0, 0.0, 100.0);

                if (curr.WriteTransferBytes > prev.WriteTransferBytes)
                    writeMBps = (curr.WriteTransferBytes - prev.WriteTransferBytes) / (1024.0 * 1024.0 * elapsedSec);

                if (curr.ReadTransferBytes > prev.ReadTransferBytes)
                    readMBps = (curr.ReadTransferBytes - prev.ReadTransferBytes) / (1024.0 * 1024.0 * elapsedSec);
            }

            string normalizedName = AppSettings.NormalizeProcessName(curr.ProcessName);
            if (KnownMediaOrChatProcesses.Contains(normalizedName))
                continue;

            // Skip raw steam.exe heuristic if Steam golden provider already detected exact manifest(s).
            if (steamDownloads.Count > 0 && string.Equals(normalizedName, "steam", StringComparison.OrdinalIgnoreCase))
                continue;

            bool isDedicatedDownloader = KnownDedicatedDownloadProcesses.Contains(normalizedName);
            bool isBrowser = KnownBrowserProcesses.Contains(normalizedName);
            bool isKnownRenderer = KnownRenderProcesses.Contains(normalizedName);
            bool isKnownArchive = KnownArchiveOrTransferProcesses.Contains(normalizedName);
            bool isObsRecording = normalizedName is "obs64" or "obs32";
            double? titlePercent = WindowsSmartShutdownProbe.TryParseProgressPercent(curr.WindowTitle);
            double totalIoMBps = writeMBps + readMBps;

            DownloadFileSnapshot? linkedFile = FindMatchingDownloadFile(normalizedName, activeDownloadFiles, matchedFilePaths);

            ActivityCategory? category = null;
            string? reason = null;

            string mbps = Loc.Pick("МБ/с", "MB/s");
            string writeLabel = Loc.Pick("запись", "write");
            string netLabel = Loc.Pick("сеть", "net");

            if (linkedFile is not null)
            {
                category = ActivityCategory.Downloading;
                matchedFilePaths.Add(linkedFile.FullPath);
                reason = writeMBps >= 0.1
                    ? Loc.Pick($"Загрузка файла {linkedFile.FileName} ({writeMBps:F1} {mbps})", $"Downloading {linkedFile.FileName} ({writeMBps:F1} {mbps})")
                    : Loc.Pick($"Активный файл загрузки: {linkedFile.FileName}", $"Active download file: {linkedFile.FileName}");
            }
            else if (isKnownRenderer && (cpuPercent >= 12.0 || writeMBps >= 0.5 || readMBps >= 2.0))
            {
                // Do not use titlePercent here: Photoshop/Lightroom show zoom percentage (e.g. "66.7%") while idle.
                category = ActivityCategory.RenderingOrProcessing;
                reason = $"{ActivityCategory.RenderingOrProcessing.ToDisplayName()} • CPU {cpuPercent:0}% • {writeLabel} {writeMBps:F1} {mbps}";
            }
            else if (isObsRecording && writeMBps >= 0.8)
            {
                // OBS only counts when actively recording/writing video to disk, not idle preview.
                category = ActivityCategory.RenderingOrProcessing;
                reason = $"{ActivityCategory.RenderingOrProcessing.ToDisplayName()} • CPU {cpuPercent:0}% • {writeLabel} {writeMBps:F1} {mbps}";
            }
            else if (isKnownArchive && (cpuPercent >= 10.0 || totalIoMBps >= 0.8 || titlePercent.HasValue))
            {
                category = ActivityCategory.FileTransferOrArchive;
                reason = titlePercent.HasValue
                    ? $"{ActivityCategory.FileTransferOrArchive.ToDisplayName()} ({titlePercent.Value:0}%)"
                    : $"{ActivityCategory.FileTransferOrArchive.ToDisplayName()} • CPU {cpuPercent:0}% • {writeLabel} {writeMBps:F1} {mbps}";
            }
            else if (isDedicatedDownloader && (writeMBps >= 0.45 || readMBps >= 3.0 || (systemNetRxMBps >= 0.8 && writeMBps >= 0.25)))
            {
                category = ActivityCategory.Downloading;
                reason = systemNetRxMBps >= 0.2
                    ? $"{ActivityCategory.Downloading.ToDisplayName()} • {writeLabel} {writeMBps:F1} {mbps} • {netLabel} {systemNetRxMBps:F1} {mbps}"
                    : $"{ActivityCategory.Downloading.ToDisplayName()} • {writeLabel} {writeMBps:F1} {mbps}";
            }
            else if (isBrowser && writeMBps >= 2.0 && systemNetRxMBps >= 1.5)
            {
                // Browsers streaming music/video write small cache bursts (~0.1-0.6 MB/s);
                // without a partial download file, require sustained high disk+network throughput.
                category = ActivityCategory.Downloading;
                reason = $"{ActivityCategory.Downloading.ToDisplayName()} • {writeLabel} {writeMBps:F1} {mbps} • {netLabel} {systemNetRxMBps:F1} {mbps}";
            }
            else if (!string.Equals(normalizedName, "explorer", StringComparison.OrdinalIgnoreCase) &&
                     !isBrowser &&
                     ((cpuPercent >= 35.0 && writeMBps >= 1.0) || writeMBps >= 4.0))
            {
                // Unknown processes must actively write output to disk — games use high CPU with ~0 MB/s disk write.
                category = writeMBps >= 4.0 && cpuPercent < 25.0
                    ? ActivityCategory.FileTransferOrArchive
                    : ActivityCategory.RenderingOrProcessing;
                reason = $"{category.Value.ToDisplayName()} • CPU {cpuPercent:0}% • {writeLabel} {writeMBps:F1} {mbps}";
            }
            else if (string.Equals(normalizedName, "explorer", StringComparison.OrdinalIgnoreCase) &&
                     explorerTransfers.Count == 0 &&
                     writeMBps >= 5.0)
            {
                category = ActivityCategory.FileTransferOrArchive;
                reason = $"{Loc.Pick("Копирование файлов", "File copy")} • {writeLabel} {writeMBps:F1} {mbps}";
            }

            if (category is not null && reason is not null)
            {
                string display = string.IsNullOrWhiteSpace(curr.WindowTitle)
                    ? curr.ProcessName
                    : $"{curr.ProcessName} — {curr.WindowTitle}";

                results.Add(new DetectedActivity(
                    pid,
                    curr.ProcessName,
                    display,
                    category.Value,
                    Math.Round(cpuPercent, 1),
                    Math.Round(writeMBps, 2),
                    Math.Round(systemNetRxMBps, 2),
                    linkedFile?.FullPath,
                    reason,
                    RelatedProcessIds: [pid]));
            }
        }

        // Collapse multi-process apps (e.g. multiple chrome.exe worker PIDs) into a single clean item.
        var groupedResults = GroupDetectedByProcessName(results, systemNetRxMBps);

        // If an active partial download file wasn't matched to any running process, add it directly.
        foreach (var file in activeDownloadFiles)
        {
            if (matchedFilePaths.Contains(file.FullPath))
                continue;

            groupedResults.Add(new DetectedActivity(
                ProcessId: 0,
                ProcessName: "Загрузка файла",
                DisplayTitle: file.FileName,
                Category: ActivityCategory.Downloading,
                CpuPercent: 0,
                DiskWriteMBps: 0,
                NetworkRxMBps: Math.Round(systemNetRxMBps, 2),
                TrackedFilePath: file.FullPath,
                ReasonSummary: $"Незавершённая загрузка в папке «Загрузки» ({file.FileName})"));
        }

        return groupedResults
            .OrderByDescending(static a => a.TrackedFilePath is not null)
            .ThenByDescending(static a => a.DiskWriteMBps)
            .ThenByDescending(static a => a.CpuPercent)
            .Take(8)
            .ToList();
    }

    private static List<DetectedActivity> GroupDetectedByProcessName(
        List<DetectedActivity> rawItems,
        double systemNetRxMBps)
    {
        var grouped = new List<DetectedActivity>(rawItems.Count);
        foreach (var group in rawItems.GroupBy(static i => AppSettings.NormalizeProcessName(i.ProcessName), StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToList();
            if (items.Count == 1)
            {
                grouped.Add(items[0]);
                continue;
            }

            // Pick the representative item that has a real window title (or the highest disk write).
            var primary = items
                .OrderByDescending(static i => i.DisplayTitle.Contains(" — ", StringComparison.Ordinal))
                .ThenByDescending(static i => i.TrackedFilePath is not null)
                .ThenByDescending(static i => i.DiskWriteMBps)
                .ThenByDescending(static i => i.CpuPercent)
                .First();

            double totalCpu = Math.Clamp(items.Sum(static i => i.CpuPercent), 0.0, 100.0);
            double totalWrite = items.Sum(static i => i.DiskWriteMBps);
            var trackedFile = items.FirstOrDefault(static i => !string.IsNullOrEmpty(i.TrackedFilePath))?.TrackedFilePath;
            var allPids = items.Select(static i => i.ProcessId).Where(static id => id > 0).Distinct().ToList();

            string mbps = Loc.Pick("МБ/с", "MB/s");
            string writeLabel = Loc.Pick("запись", "write");
            string netLabel = Loc.Pick("сеть", "net");

            bool isVirtualMarker = trackedFile is not null &&
                                   (trackedFile.StartsWith(SteamMarkerPrefix, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(trackedFile, ExplorerCopyMarker, StringComparison.OrdinalIgnoreCase));

            string summary;
            if (isVirtualMarker)
            {
                summary = items.Count > 1
                    ? $"{primary.ReasonSummary} (+{items.Count - 1})"
                    : primary.ReasonSummary;
            }
            else if (trackedFile is not null)
            {
                summary = Loc.Pick($"Загрузка файла {Path.GetFileName(trackedFile)} ({totalWrite:F1} {mbps})", $"Downloading {Path.GetFileName(trackedFile)} ({totalWrite:F1} {mbps})");
            }
            else if (primary.Category == ActivityCategory.Downloading && systemNetRxMBps >= 0.2)
            {
                summary = $"{primary.Category.ToDisplayName()} • {writeLabel} {totalWrite:F1} {mbps} • {netLabel} {systemNetRxMBps:F1} {mbps}";
            }
            else
            {
                summary = $"{primary.Category.ToDisplayName()} • CPU {totalCpu:0}% • {writeLabel} {totalWrite:F1} {mbps}";
            }

            if (allPids.Count > 1)
            {
                summary += Loc.Pick($" ({allPids.Count} проц.)", $" ({allPids.Count} proc.)");
            }

            grouped.Add(primary with
            {
                CpuPercent = Math.Round(totalCpu, 1),
                DiskWriteMBps = Math.Round(totalWrite, 2),
                NetworkRxMBps = Math.Round(systemNetRxMBps, 2),
                TrackedFilePath = trackedFile,
                ReasonSummary = summary,
                RelatedProcessIds = allPids
            });
        }

        return grouped;
    }

    private static DownloadFileSnapshot? FindMatchingDownloadFile(
        string normalizedProcessName,
        List<DownloadFileSnapshot> activeFiles,
        HashSet<string> alreadyMatched)
    {
        foreach (var file in activeFiles)
        {
            if (alreadyMatched.Contains(file.FullPath))
                continue;

            string ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            bool matches = ext switch
            {
                ".crdownload" => normalizedProcessName is "chrome" or "msedge" or "browser" or "opera" or "brave" or "vivaldi",
                ".part" => normalizedProcessName is "firefox" or "jdownloader2",
                ".!qb" => normalizedProcessName is "qbittorrent",
                ".!ut" => normalizedProcessName is "utorrent" or "bittorrent",
                ".aria2" => normalizedProcessName is "aria2c",
                ".opdownload" => normalizedProcessName is "opera",
                _ => KnownDedicatedDownloadProcesses.Contains(normalizedProcessName) || KnownBrowserProcesses.Contains(normalizedProcessName)
            };

            if (matches)
                return file;
        }

        return null;
    }

    private void OnMonitorTick(object? _)
    {
        SmartShutdownState? stateToPublish = null;
        SmartShutdownState? warningToStart = null;
        OperationResult? userActiveNotice = null;

        lock (_sync)
        {
            if (_disposed || _state.Phase != SmartShutdownPhase.Monitoring)
                return;

            var currSamples = _probe.CaptureProcessSamples();
            ulong currNet = _probe.GetSystemNetworkBytesReceived();
            var now = _timeProvider.GetUtcNow();
            double elapsedSec = Math.Max(0.5, (now - _lastSampleAt).TotalSeconds);
            int cpuCount = Math.Max(1, Environment.ProcessorCount);

            double netRxMBps = currNet >= _lastNetBytes
                ? (currNet - _lastNetBytes) / (1024.0 * 1024.0 * elapsedSec)
                : 0.0;

            var updatedActivities = new List<DetectedActivity>(_state.Activities.Count);
            bool anyActive = false;
            bool allProcessesExited = true;
            IReadOnlyList<SteamActiveDownload>? cachedSteamDownloads = null;
            IReadOnlyList<ExplorerTransferInfo>? cachedExplorerTransfers = null;
            IReadOnlyList<DownloadFileSnapshot>? cachedDownloadFiles = null;

            foreach (var item in _state.Activities)
            {
                // Golden provider 1: Steam manifest tracking (handles download -> unpacking/patching & queues!)
                if (item.TrackedFilePath is not null && item.TrackedFilePath.StartsWith(SteamMarkerPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    cachedSteamDownloads ??= _probe.ScanSteamDownloads();
                    bool steamStillActive = cachedSteamDownloads.Count > 0;
                    allProcessesExited = false;
                    if (steamStillActive) anyActive = true;

                    var primarySteam = cachedSteamDownloads.FirstOrDefault();
                    string steamSummary = primarySteam is not null
                        ? (primarySteam.IsStagingOrPatching
                            ? Loc.Pick($"Распаковка {primarySteam.Name} ({primarySteam.ProgressPercent}%)", $"Unpacking {primarySteam.Name} ({primarySteam.ProgressPercent}%)")
                            : Loc.Pick($"Загрузка {primarySteam.Name} ({primarySteam.ProgressPercent}%)", $"Downloading {primarySteam.Name} ({primarySteam.ProgressPercent}%)"))
                        : Loc.Pick("Загрузки Steam завершены", "Steam downloads finished");

                    updatedActivities.Add(item with
                    {
                        NetworkRxMBps = Math.Round(netRxMBps, 2),
                        IsCompleted = !steamStillActive,
                        ReasonSummary = steamSummary
                    });
                    continue;
                }

                // Golden provider 2: Windows Explorer OperationStatusWindow tracking
                if (string.Equals(item.TrackedFilePath, ExplorerCopyMarker, StringComparison.OrdinalIgnoreCase))
                {
                    cachedExplorerTransfers ??= _probe.ScanExplorerTransfers();
                    bool copyActive = cachedExplorerTransfers.Count > 0;
                    allProcessesExited = false;
                    if (copyActive) anyActive = true;

                    var t = cachedExplorerTransfers.FirstOrDefault();
                    string copySummary = t is not null
                        ? (t.ProgressPercent.HasValue
                            ? Loc.Pick($"Копирование ({t.ProgressPercent.Value:0}%)", $"Copying ({t.ProgressPercent.Value:0}%)")
                            : Loc.Pick("Копирование продолжается…", "Copying in progress…"))
                        : Loc.Pick("Копирование завершено", "Copy completed");

                    updatedActivities.Add(item with
                    {
                        IsCompleted = !copyActive,
                        ReasonSummary = copySummary
                    });
                    continue;
                }

                bool fileStillActive = false;
                if (!string.IsNullOrEmpty(item.TrackedFilePath))
                {
                    if (File.Exists(item.TrackedFilePath))
                    {
                        allProcessesExited = false;
                        try
                        {
                            var fi = new FileInfo(item.TrackedFilePath);
                            bool changed = !_lastFileStates.TryGetValue(item.TrackedFilePath, out var prevFile) ||
                                           fi.Length != prevFile.Length ||
                                           fi.LastWriteTimeUtc != prevFile.LastWriteUtc;
                            _lastFileStates[item.TrackedFilePath] = (fi.Length, fi.LastWriteTimeUtc);
                            fileStillActive = changed || (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds < 20;
                        }
                        catch
                        {
                            fileStillActive = true;
                        }
                    }
                    else
                    {
                        // Check if a queued download file started in the same download folder!
                        cachedDownloadFiles ??= _probe.ScanActiveDownloadFiles();
                        if (cachedDownloadFiles.Count > 0)
                        {
                            allProcessesExited = false;
                            fileStillActive = true;
                        }
                    }
                }

                if (item.ProcessId <= 0)
                {
                    if (fileStillActive) anyActive = true;
                    updatedActivities.Add(item with
                    {
                        NetworkRxMBps = Math.Round(netRxMBps, 2),
                        IsCompleted = !fileStillActive,
                        ReasonSummary = fileStillActive
                            ? Loc.Pick($"Загрузка файла продолжается… (сеть {netRxMBps:F1} МБ/с)", $"File download in progress… (net {netRxMBps:F1} MB/s)")
                            : Loc.Pick("Файл загрузки завершён", "Download finished")
                    });
                    continue;
                }

                // Dynamic PID matching by normalized process name so worker respawns (Chrome/FFmpeg/HandBrake) stay tracked!
                string normProc = AppSettings.NormalizeProcessName(item.ProcessName);
                var dynamicPids = currSamples.Values
                    .Where(s => string.Equals(AppSettings.NormalizeProcessName(s.ProcessName), normProc, StringComparison.OrdinalIgnoreCase))
                    .Select(static s => s.ProcessId)
                    .ToList();

                var trackedPids = dynamicPids.Count > 0
                    ? dynamicPids
                    : (item.RelatedProcessIds is { Count: > 0 } ? item.RelatedProcessIds : [item.ProcessId]);

                bool anyPidRunning = false;
                double cpu = 0;
                double writeMBps = 0;
                double readMBps = 0;
                double? titleProgress = null;

                foreach (int pid in trackedPids)
                {
                    bool pidRunning = currSamples.TryGetValue(pid, out var sample) || _probe.IsProcessRunning(pid);
                    if (!pidRunning)
                        continue;

                    anyPidRunning = true;
                    if (sample is not null)
                    {
                        titleProgress ??= WindowsSmartShutdownProbe.TryParseProgressPercent(sample.WindowTitle);
                        if (_lastSamples is not null && _lastSamples.TryGetValue(pid, out var prevSample))
                        {
                            double cpuDeltaMs = (sample.TotalCpuTime - prevSample.TotalCpuTime).TotalMilliseconds;
                            if (cpuDeltaMs > 0)
                                cpu += Math.Clamp((cpuDeltaMs / (elapsedSec * 1000.0 * cpuCount)) * 100.0, 0.0, 100.0);

                            if (sample.WriteTransferBytes > prevSample.WriteTransferBytes)
                                writeMBps += (sample.WriteTransferBytes - prevSample.WriteTransferBytes) / (1024.0 * 1024.0 * elapsedSec);

                            if (sample.ReadTransferBytes > prevSample.ReadTransferBytes)
                                readMBps += (sample.ReadTransferBytes - prevSample.ReadTransferBytes) / (1024.0 * 1024.0 * elapsedSec);
                        }
                    }
                }

                cpu = Math.Clamp(cpu, 0.0, 100.0);

                if (!anyPidRunning)
                {
                    updatedActivities.Add(item with
                    {
                        CpuPercent = 0,
                        DiskWriteMBps = 0,
                        NetworkRxMBps = 0,
                        IsCompleted = true,
                        ReasonSummary = Loc.Pick("Процесс завершён", "Process exited")
                    });
                    continue;
                }

                allProcessesExited = false;

                bool isBrowserDownload = item.Category == ActivityCategory.Downloading && KnownBrowserProcesses.Contains(normProc);
                bool processActive;
                if (isBrowserDownload)
                {
                    // Never let an idle YouTube/music tab (CPU > 6%) keep a completed browser download alive forever!
                    processActive = fileStillActive || (writeMBps >= 1.0 && netRxMBps >= 0.8);
                }
                else
                {
                    bool useTitleProgress = item.Category == ActivityCategory.FileTransferOrArchive ||
                                            string.Equals(normProc, "handbrake", StringComparison.OrdinalIgnoreCase);
                    processActive = fileStillActive ||
                                    (useTitleProgress && titleProgress.HasValue && titleProgress.Value < 100.0) ||
                                    cpu >= 8.0 ||
                                    writeMBps >= 0.15 ||
                                    readMBps >= 1.5 ||
                                    (item.Category == ActivityCategory.Downloading && netRxMBps >= 0.4 && writeMBps >= 0.08);
                }

                if (processActive)
                    anyActive = true;

                string mbps = Loc.Pick("МБ/с", "MB/s");
                string writeLabel = Loc.Pick("запись", "write");
                string liveSummary = processActive
                    ? $"{item.Category.ToDisplayName()} • CPU {cpu:0}% • {writeLabel} {writeMBps:F1} {mbps}"
                    : $"{Loc.Pick("Ожидание простоя", "Waiting for idle")} • CPU {cpu:0}% • {writeLabel} {writeMBps:F2} {mbps}";

                updatedActivities.Add(item with
                {
                    CpuPercent = Math.Round(cpu, 1),
                    DiskWriteMBps = Math.Round(writeMBps, 2),
                    NetworkRxMBps = Math.Round(netRxMBps, 2),
                    IsCompleted = !processActive,
                    ReasonSummary = liveSummary
                });
            }

            _lastSamples = currSamples;
            _lastNetBytes = currNet;
            _lastSampleAt = now;

            bool hasDownloadTask = _state.Activities.Any(static a => a.Category == ActivityCategory.Downloading);
            int baseThreshold = _hasCustomIdleThreshold
                ? _idleConfirmThresholdSeconds
                : (hasDownloadTask ? DownloadIdleConfirmSeconds : DefaultIdleConfirmSeconds);

            int threshold = allProcessesExited
                ? Math.Min(ExitedProcessConfirmSeconds, baseThreshold)
                : baseThreshold;

            int nextIdleSeconds = anyActive
                ? 0
                : _state.IdleConfirmSeconds + (int)Math.Max(1, Math.Round(elapsedSec));

            if (nextIdleSeconds >= threshold)
            {
                _monitorTimer?.Dispose();
                _monitorTimer = null;

                // Protect active user: if mouse/keyboard was used within the last 60s, don't force-shutdown!
                if (_probe.GetUserIdleTime() < TimeSpan.FromSeconds(60))
                {
                    _probe.SetSystemKeepAwake(false);
                    _state = SmartShutdownState.Idle(_state.TargetAction);
                    stateToPublish = _state;
                    userActiveNotice = OperationResult.Ok(Loc.Pick(
                        "Задачи завершились! Вы сейчас за ПК — автовыключение отменено.",
                        "Tasks finished! You're at your PC — auto-shutdown cancelled."));
                }
                else
                {
                    // Transition to 30-second warning countdown!
                    _state = new SmartShutdownState(
                        SmartShutdownPhase.WarningCountdown,
                        _state.TargetAction,
                        updatedActivities,
                        Loc.Pick(
                            $"Задачи завершены! ПК выполнит «{_state.TargetAction.ToDisplayName()}» через {_warningDurationSeconds} сек.",
                            $"Tasks finished! PC will run {_state.TargetAction.ToDisplayName()} in {_warningDurationSeconds}s."),
                        _warningDurationSeconds,
                        threshold,
                        threshold);

                    warningToStart = _state;
                    stateToPublish = _state;

                    _warningTimer = _timeProvider.CreateTimer(OnWarningTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
                }
            }
            else
            {
                string detail = anyActive
                    ? Loc.Pick(
                        $"Отслеживание активно — ПК выполнит «{_state.TargetAction.ToDisplayName()}» после завершения.",
                        $"Monitoring active — PC will run {_state.TargetAction.ToDisplayName()} when done.")
                    : Loc.Pick(
                        $"Активность стихла — подтверждение завершения ({nextIdleSeconds}/{threshold} сек)…",
                        $"Activity stopped — confirming completion ({nextIdleSeconds}/{threshold}s)…");

                _state = _state with
                {
                    Activities = updatedActivities,
                    StatusDetail = detail,
                    IdleConfirmSeconds = nextIdleSeconds,
                    IdleConfirmThresholdSeconds = threshold
                };
                stateToPublish = _state;
            }
        }

        if (stateToPublish is not null)
            StateChanged?.Invoke(this, stateToPublish);

        if (userActiveNotice is not null)
            ActionExecuted?.Invoke(this, userActiveNotice);

        if (warningToStart is not null)
        {
            _logger.Info(nameof(SmartShutdownService), $"Отслеживаемые процессы завершились. Запущен 30-секундный отсчёт перед {warningToStart.TargetAction}.");
            FinalWarningStarted?.Invoke(this, warningToStart);
        }
    }

    private void OnWarningTick(object? _)
    {
        SmartShutdownState? stateToPublish = null;
        PowerAction? actionToExecute = null;

        lock (_sync)
        {
            if (_disposed || _state.Phase != SmartShutdownPhase.WarningCountdown)
                return;

            int nextRemaining = _state.WarningSecondsRemaining - 1;
            if (nextRemaining <= 0)
            {
                actionToExecute = _state.TargetAction;
                StopTimersAndKeepAwakeUnlocked();
                _state = SmartShutdownState.Idle(_state.TargetAction);
                stateToPublish = _state;
            }
            else
            {
                _state = _state with
                {
                    WarningSecondsRemaining = nextRemaining,
                    StatusDetail = Loc.Pick(
                        $"Задачи завершены! ПК выполнит «{_state.TargetAction.ToDisplayName()}» через {nextRemaining} сек.",
                        $"Tasks finished! PC will run {_state.TargetAction.ToDisplayName()} in {nextRemaining}s.")
                };
                stateToPublish = _state;
            }
        }

        if (stateToPublish is not null)
            StateChanged?.Invoke(this, stateToPublish);

        if (actionToExecute is not null)
        {
            _logger.Info(nameof(SmartShutdownService), $"Выполнение действия умного выключения: {actionToExecute}.");
            var res = _powerService.ExecuteAction(actionToExecute.Value);
            ActionExecuted?.Invoke(this, res);
        }
    }

    private void SetState(SmartShutdownState state)
    {
        lock (_sync)
        {
            _state = state;
        }
        StateChanged?.Invoke(this, state);
    }

    private void StopTimersAndKeepAwake()
    {
        lock (_sync)
        {
            StopTimersAndKeepAwakeUnlocked();
        }
    }

    private void StopTimersAndKeepAwakeUnlocked()
    {
        _monitorTimer?.Dispose();
        _monitorTimer = null;
        _warningTimer?.Dispose();
        _warningTimer = null;
        _probe.SetSystemKeepAwake(false);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            StopTimersAndKeepAwakeUnlocked();
        }
    }
}
