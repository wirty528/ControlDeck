using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class LateNightWatcherService : ILateNightWatcherService
{
    private static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(2);
    private static readonly string[] ActiveDownloadExtensions = [".crdownload", ".part", ".!qb", ".opdownload", ".tmp", ".aria2", ".fdmdownload"];
    private const int EarlyMorningCutoffHour = 5;

    private readonly ISmartShutdownService _smartShutdownService;
    private readonly ISettingsService _settingsService;
    private readonly IResourceOptimizationService _resourceOptimization;
    private readonly AppLogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _pollInterval;
    private readonly Lock _sync = new();

    private ITimer? _timer;
    private FileSystemWatcher? _downloadsWatcher;
    private DateTimeOffset? _cooldownUntilUtc;
    private int _evaluating;
    private bool _disposed;

    public event EventHandler<IReadOnlyList<DetectedActivity>>? LateNightActivityDetected;

    public LateNightWatcherService(
        ISmartShutdownService smartShutdownService,
        ISettingsService settingsService,
        IResourceOptimizationService resourceOptimization,
        AppLogger logger,
        TimeProvider? timeProvider = null,
        TimeSpan? pollInterval = null)
    {
        _smartShutdownService = smartShutdownService;
        _settingsService = settingsService;
        _resourceOptimization = resourceOptimization;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(10);
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _timer is not null)
                return;

            _timer = _timeProvider.CreateTimer(
                _ => _ = EvaluateOnceAsync(),
                null,
                _pollInterval,
                _pollInterval);

            TryStartDownloadsWatcher();
        }
    }

    private void TryStartDownloadsWatcher()
    {
        try
        {
            string downloadsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");
            if (!Directory.Exists(downloadsDir))
                return;

            var watcher = new FileSystemWatcher(downloadsDir)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true
            };
            watcher.Created += OnDownloadFileEvent;
            watcher.Renamed += OnDownloadFileEvent;
            _downloadsWatcher = watcher;
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(LateNightWatcherService), "Не удалось запустить мгновенное отслеживание папки Загрузки.", ex);
        }
    }

    private void OnDownloadFileEvent(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;

        string ext = Path.GetExtension(e.Name ?? string.Empty);
        if (!ActiveDownloadExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            return;

        if (!IsLateNightHour(_timeProvider.GetLocalNow().Hour, _settingsService.Current.LateNightStartHour))
            return;

        // Short 1.5s delay so disk write counters / browser temp file are visible to the probe.
        _ = Task.Delay(1500).ContinueWith(_ => _ = EvaluateOnceAsync());
    }

    public void DeclineForCooldown()
    {
        lock (_sync)
        {
            _cooldownUntilUtc = _timeProvider.GetUtcNow() + DefaultCooldown;
        }
        _logger.Info(nameof(LateNightWatcherService), "Ночное предложение отложено пользователем на 2 часа.");
    }

    public void DisablePermanently()
    {
        var updated = _settingsService.Current;
        updated.LateNightSuggestionsEnabled = false;
        _settingsService.Save(updated);
        _logger.Info(nameof(LateNightWatcherService), "Ночные предложения умного выключения отключены пользователем.");
    }

    public async Task<bool> EvaluateOnceAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _evaluating, 1) == 1)
            return false;

        try
        {
            var settings = _settingsService.Current;
            if (!settings.LateNightSuggestionsEnabled)
                return false;

            if (_resourceOptimization.IsEcoModeActive)
                return false;

            if (_smartShutdownService.CurrentState.IsArmed)
                return false;

            var nowUtc = _timeProvider.GetUtcNow();
            lock (_sync)
            {
                if (_disposed)
                    return false;

                if (_cooldownUntilUtc is not null && nowUtc < _cooldownUntilUtc.Value)
                    return false;
            }

            if (!IsLateNightHour(_timeProvider.GetLocalNow().Hour, settings.LateNightStartHour))
                return false;

            var activities = await _smartShutdownService.ProbeActiveTasksQuietlyAsync(cancellationToken).ConfigureAwait(false);
            if (activities.Count == 0)
                return false;

            lock (_sync)
            {
                _cooldownUntilUtc = _timeProvider.GetUtcNow() + DefaultCooldown;
            }

            _logger.Info(nameof(LateNightWatcherService), $"Обнаружена поздняя активность ({activities[0].DisplayTitle}) — отправка предложения умного выключения.");
            LateNightActivityDetected?.Invoke(this, activities);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(LateNightWatcherService), "Ошибка фоновой проверки поздней активности.", ex);
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _evaluating, 0);
        }
    }

    public static bool IsLateNightHour(int currentHour, int startHour)
    {
        startHour = Math.Clamp(startHour, 0, 23);
        if (startHour >= EarlyMorningCutoffHour)
        {
            return currentHour >= startHour || currentHour < EarlyMorningCutoffHour;
        }

        return currentHour >= startHour && currentHour < EarlyMorningCutoffHour;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            if (_downloadsWatcher is not null)
            {
                _downloadsWatcher.EnableRaisingEvents = false;
                _downloadsWatcher.Created -= OnDownloadFileEvent;
                _downloadsWatcher.Renamed -= OnDownloadFileEvent;
                _downloadsWatcher.Dispose();
                _downloadsWatcher = null;
            }
        }
    }
}
