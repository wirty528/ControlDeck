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
        "bg3", "bg3_dx11", "rdr2", "deadlock", "cod", "fc24", "fc25", "starfield",
        "trainsimworld", "eurotrucks2", "amtrucks", "beamng.drive.x64", "worldoftanks", "warthunder"
    };

    private static readonly string[] GameInstallPathMarkers =
    [
        @"\steamapps\common\",
        @"\epic games\",
        @"\xboxgames\",
        @"\gog galaxy\games\",
        @"\ea games\",
        @"\origin games\",
        @"\ubisoft game launcher\games\",
        @"\riot games\",
        @"\battlenet\",
        @"\games\"
    ];

    private const long HeavyFullscreenRamThresholdBytes = 1200L * 1024L * 1024L;
    private const long GamePathRamThresholdBytes = 350L * 1024L * 1024L;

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
                TimeSpan.FromSeconds(3),
                TimeSpan.FromSeconds(6));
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

        // 1. Check foreground window first (unless Control Deck itself is currently focused on top of a game).
        nint fg = NativeSystemInfoMethods.GetForegroundWindow();
        if (fg != 0)
        {
            NativeWindowMethods.GetWindowThreadProcessId(fg, out uint rawPid);
            int pid = unchecked((int)rawPid);
            if (pid > 4 && pid != Environment.ProcessId)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    string procName = proc.ProcessName;
                    long workingSet = proc.WorkingSet64;
                    string? exePath = TryGetProcessPath(proc);

                    if (IsKnownOrHeuristicGame(procName, exePath, workingSet))
                    {
                        appName = procName;
                        return true;
                    }

                    if (qunsFullscreen)
                    {
                        appName = procName;
                        return true;
                    }

                    if (workingSet >= HeavyFullscreenRamThresholdBytes && IsWindowCoveringMonitor(fg))
                    {
                        appName = procName;
                        return true;
                    }
                }
                catch
                {
                    if (qunsFullscreen)
                    {
                        appName = "Полноэкранное приложение";
                        return true;
                    }
                }
            }
        }
        else if (qunsFullscreen)
        {
            appName = "Полноэкранное приложение";
            return true;
        }

        // 2. Also detect any running game even when Control Deck is open on top of it (or user alt-tabbed briefly).
        return DetectRunningGameProcess(out appName);
    }

    public static bool IsKnownOrHeuristicGame(string processName, string? executablePath, long workingSetBytes)
    {
        string normalized = AppSettings.NormalizeProcessName(processName);
        if (string.IsNullOrWhiteSpace(normalized))
            return false;

        if (KnownGameProcesses.Contains(normalized))
            return true;

        // Unreal Engine 4/5 & common Windows game shipping binaries.
        if (normalized.EndsWith("-win64-shipping", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith("-wingdk-shipping", StringComparison.OrdinalIgnoreCase))
            return true;

        // Any heavyweight process launched from Steam / Epic / Xbox / GOG / EA / Ubisoft / Riot / Games folders.
        if (!string.IsNullOrWhiteSpace(executablePath) && workingSetBytes >= GamePathRamThresholdBytes)
        {
            foreach (string marker in GameInstallPathMarkers)
            {
                if (executablePath.Contains(marker, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static bool DetectRunningGameProcess(out string? appName)
    {
        appName = null;
        int currentPid = Environment.ProcessId;

        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { return false; }

        foreach (var proc in processes)
        {
            try
            {
                if (proc.Id <= 4 || proc.Id == currentPid)
                    continue;

                // Only check processes that own a real window so background launchers/updaters don't trigger.
                if (proc.MainWindowHandle == nint.Zero)
                    continue;

                string procName = proc.ProcessName;
                long workingSet = proc.WorkingSet64;
                string? exePath = TryGetProcessPath(proc);

                if (IsKnownOrHeuristicGame(procName, exePath, workingSet))
                {
                    appName = procName;
                    return true;
                }

                if (workingSet >= HeavyFullscreenRamThresholdBytes && IsWindowCoveringMonitor(proc.MainWindowHandle))
                {
                    appName = procName;
                    return true;
                }
            }
            catch
            {
                // Ignore protected or exited processes.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return false;
    }

    private static string? TryGetProcessPath(Process proc)
    {
        try { return proc.MainModule?.FileName; }
        catch { return null; }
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
