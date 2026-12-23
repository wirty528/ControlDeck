using System.Diagnostics;
using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class ResourceOptimizationService : IResourceOptimizationService
{
    private static readonly HashSet<string> KnownGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2", "dota2", "valorant", "valorant-win64-shipping", "gta5", "cyberpunk2077",
        "eldenring", "witcher3", "javaw", "r5apex", "fortniteclient-win64-shipping",
        "overwatch", "tslgame", "rustclient", "aces", "escapefromtarkov", "helldivers2",
        "bg3", "bg3_dx11", "rdr2", "deadlock", "cod", "fc24", "fc25", "starfield"
    };

    private const long HeavyFullscreenRamThresholdBytes = 1200L * 1024L * 1024L;

    private readonly ISettingsService _settingsService;
    private readonly AppLogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();

    private ITimer? _pollTimer;
    private bool _isEcoModeActive;
    private string? _activeDemandingAppName;
    private bool _isHiddenToTray;
    private bool _disposed;

    public bool IsEcoModeActive
    {
        get
        {
            lock (_sync) { return _isEcoModeActive; }
        }
    }

    public string? ActiveDemandingAppName
    {
        get
        {
            lock (_sync) { return _activeDemandingAppName; }
        }
    }

    public event EventHandler<bool>? EcoModeChanged;

    public ResourceOptimizationService(
        ISettingsService settingsService,
        AppLogger logger,
        TimeProvider? timeProvider = null)
    {
        _settingsService = settingsService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _pollTimer is not null)
                return;

            _pollTimer = _timeProvider.CreateTimer(
                OnPollTick,
                null,
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(15));
        }
    }

    public void OnAppHiddenToTray()
    {
        bool ecoActive;
        lock (_sync)
        {
            _isHiddenToTray = true;
            ecoActive = _isEcoModeActive;
        }

        if (ecoActive)
        {
            SetProcessPriority(ProcessPriorityClass.Idle);
            TrimMemoryFootprint();
        }
        else
        {
            // Keep working set warm in normal mode so re-opening Control Deck is instant and smooth.
            SetProcessPriority(ProcessPriorityClass.Normal);
        }
    }

    public void OnAppShown()
    {
        bool ecoActive;
        lock (_sync)
        {
            _isHiddenToTray = false;
            ecoActive = _isEcoModeActive;
        }

        // Smooth high-refresh UI responsiveness in normal mode; stay minimal in Game Eco Mode.
        SetProcessPriority(ecoActive ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.AboveNormal);
    }

    public void TrimMemoryFootprint()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: false, compacting: true);
            NativeSystemInfoMethods.EmptyWorkingSet(NativePowerMethods.GetCurrentProcess());
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(ResourceOptimizationService), "Не удалось освободить неиспользуемую память (working set).", ex);
        }
    }

    private void OnPollTick(object? _)
    {
        if (!_settingsService.Current.GameOptimizationEnabled)
        {
            UpdateEcoState(false, null);
            return;
        }

        try
        {
            bool detected = DetectDemandingForegroundApp(out var appName);
            UpdateEcoState(detected, appName);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(ResourceOptimizationService), "Ошибка проверки игрового/тяжёлого режима.", ex);
        }
    }

    private void UpdateEcoState(bool active, string? appName)
    {
        bool changed;
        bool hidden;
        lock (_sync)
        {
            if (_disposed) return;
            changed = _isEcoModeActive != active;
            _isEcoModeActive = active;
            _activeDemandingAppName = active ? appName : null;
            hidden = _isHiddenToTray;
        }

        if (!changed)
            return;

        if (active)
        {
            _logger.Info(nameof(ResourceOptimizationService), $"Обнаружено ресурсоёмкое приложение ({appName ?? "полноэкранный режим"}) — включён ультра-лёгкий игровой режим.");
            SetProcessPriority(hidden ? ProcessPriorityClass.Idle : ProcessPriorityClass.BelowNormal);
            TrimMemoryFootprint();
        }
        else
        {
            _logger.Info(nameof(ResourceOptimizationService), "Ресурсоёмкое приложение закрыто/свёрнуто — выход из игрового режима.");
            SetProcessPriority(hidden ? ProcessPriorityClass.Normal : ProcessPriorityClass.AboveNormal);
        }

        EcoModeChanged?.Invoke(this, active);
    }

    private static bool DetectDemandingForegroundApp(out string? appName)
    {
        appName = null;

        bool qunsFullscreen = false;
        if (NativeSystemInfoMethods.SHQueryUserNotificationState(out int stateVal) == 0)
        {
            var quns = (NativeSystemInfoMethods.QUERY_USER_NOTIFICATION_STATE)stateVal;
            if (quns is NativeSystemInfoMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or NativeSystemInfoMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
                or NativeSystemInfoMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
            {
                qunsFullscreen = true;
            }
        }

        nint fg = NativeSystemInfoMethods.GetForegroundWindow();
        if (fg == 0)
        {
            if (qunsFullscreen)
            {
                appName = "Полноэкранное приложение";
                return true;
            }
            return false;
        }

        NativeWindowMethods.GetWindowThreadProcessId(fg, out uint rawPid);
        int pid = unchecked((int)rawPid);
        if (pid <= 4 || pid == Environment.ProcessId)
            return false;

        string procName = string.Empty;
        long workingSet = 0;

        try
        {
            using var proc = Process.GetProcessById(pid);
            procName = proc.ProcessName;
            workingSet = proc.WorkingSet64;
        }
        catch
        {
            if (qunsFullscreen)
            {
                appName = "Полноэкранное приложение";
                return true;
            }
            return false;
        }

        string normalized = AppSettings.NormalizeProcessName(procName);
        if (KnownGameProcesses.Contains(normalized))
        {
            appName = procName;
            return true;
        }

        if (qunsFullscreen)
        {
            appName = procName;
            return true;
        }

        // Borderless fullscreen game/heavy app detection: covers monitor bounds and uses > 1.2 GB RAM.
        if (workingSet >= HeavyFullscreenRamThresholdBytes && IsWindowCoveringMonitor(fg))
        {
            appName = procName;
            return true;
        }

        return false;
    }

    private static bool IsWindowCoveringMonitor(nint hWnd)
    {
        if (!NativeSystemInfoMethods.GetWindowRect(hWnd, out var rect))
            return false;

        var center = new NativeWindowMethods.POINT
        {
            X = (rect.Left + rect.Right) / 2,
            Y = (rect.Top + rect.Bottom) / 2
        };

        nint hMon = NativeWindowMethods.MonitorFromPoint(center, NativeWindowMethods.MONITOR_DEFAULTTONEAREST);
        var mi = new NativeWindowMethods.MONITORINFO
        {
            cbSize = (uint)Marshal.SizeOf<NativeWindowMethods.MONITORINFO>()
        };

        if (!NativeWindowMethods.GetMonitorInfo(hMon, ref mi))
            return false;

        var mon = mi.rcMonitor;
        return rect.Left <= mon.Left + 2 &&
               rect.Top <= mon.Top + 2 &&
               rect.Right >= mon.Right - 2 &&
               rect.Bottom >= mon.Bottom - 2;
    }

    private void SetProcessPriority(ProcessPriorityClass priority)
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            if (current.PriorityClass != priority)
            {
                current.PriorityClass = priority;
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(ResourceOptimizationService), $"Не удалось установить приоритет {priority}.", ex);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _pollTimer?.Dispose();
            _pollTimer = null;
        }
    }
}
