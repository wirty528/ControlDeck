using System.Diagnostics;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class WindowManagerService : IWindowManagerService
{
    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow",
        "Button",
        "Windows.UI.Core.CoreWindow",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow"
    };

    private static readonly HashSet<string> IgnoredShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "TextInputHost",
        "StartMenuExperienceHost",
        "SearchHost",
        "ShellExperienceHost",
        "LockApp",
        "SystemSettingsBroker",
        "ApplicationFrameHost"
    };

    private readonly ISettingsService _settingsService;
    private readonly IProcessMonitorService _processMonitorService;
    private readonly AppLogger _logger;

    public WindowManagerService(
        ISettingsService settingsService,
        IProcessMonitorService processMonitorService,
        AppLogger logger)
    {
        _settingsService = settingsService;
        _processMonitorService = processMonitorService;
        _logger = logger;
    }

    public IReadOnlyList<WindowEntry> GetOpenUserWindows(nint excludeWindowHandle = 0)
    {
        var entries = new List<WindowEntry>();
        var shellHwnd = NativeWindowMethods.GetShellWindow();
        var currentPid = Environment.ProcessId;

        NativeWindowMethods.EnumWindows((hWnd, _) =>
        {
            try
            {
                if (hWnd == 0 || hWnd == shellHwnd || hWnd == excludeWindowHandle)
                    return true;

                if (!NativeWindowMethods.IsWindowVisible(hWnd))
                    return true;

                int titleLen = NativeWindowMethods.GetWindowTextLength(hWnd);
                if (titleLen <= 0)
                    return true;

                nint exStyle = NativeWindowMethods.GetWindowLongPtr(hWnd, NativeWindowMethods.GWL_EXSTYLE);
                if ((exStyle & NativeWindowMethods.WS_EX_TOOLWINDOW) != 0)
                    return true;

                // Skip owned dialog/popup windows unless explicitly marked as an app window.
                if (NativeWindowMethods.GetWindow(hWnd, NativeWindowMethods.GW_OWNER) != 0 &&
                    (exStyle & NativeWindowMethods.WS_EX_APPWINDOW) == 0)
                {
                    return true;
                }

                // Skip cloaked UWP / suspended / hidden-desktop windows.
                if (NativeWindowMethods.DwmGetWindowAttribute(
                        hWnd,
                        NativeWindowMethods.DWMWA_CLOAKED,
                        out int cloaked,
                        sizeof(int)) == 0 && cloaked != 0)
                {
                    return true;
                }

                var classBuf = new char[256];
                int classLen = NativeWindowMethods.GetClassName(hWnd, classBuf, classBuf.Length);
                var className = classLen > 0 ? new string(classBuf, 0, classLen) : string.Empty;
                if (IgnoredWindowClasses.Contains(className))
                    return true;

                var titleBuf = new char[titleLen + 1];
                int actualTitleLen = NativeWindowMethods.GetWindowText(hWnd, titleBuf, titleBuf.Length);
                var title = actualTitleLen > 0 ? new string(titleBuf, 0, actualTitleLen).Trim() : string.Empty;
                if (string.IsNullOrWhiteSpace(title))
                    return true;

                NativeWindowMethods.GetWindowThreadProcessId(hWnd, out uint rawPid);
                int pid = unchecked((int)rawPid);
                if (pid <= 4 || pid == currentPid)
                    return true;

                string processName = $"pid:{pid}";
                string exePath = string.Empty;

                try
                {
                    using var proc = Process.GetProcessById(pid);
                    processName = proc.ProcessName;
                    try
                    {
                        exePath = proc.MainModule?.FileName ?? string.Empty;
                    }
                    catch
                    {
                        // Access to MainModule can be denied for elevated processes — non-fatal.
                    }
                }
                catch
                {
                    return true;
                }

                if (IgnoredShellProcesses.Contains(processName))
                    return true;

                // Skip desktop shell explorer windows that are not normal Explorer folder windows.
                if (string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(className, "CabinetWClass", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                bool whitelisted = _settingsService.IsWhitelisted(processName);
                entries.Add(new WindowEntry(hWnd, title, pid, processName, exePath, whitelisted));
            }
            catch (Exception ex)
            {
                _logger.Warning(nameof(WindowManagerService), $"Пропуск окна 0x{hWnd:X} при перечислении.", ex);
            }

            return true;
        }, 0);

        return entries;
    }

    public async Task<SoftCloseResult> SoftCloseAllWindowsAsync(
        nint excludeWindowHandle,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default)
    {
        var timeout = waitTimeout < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(4) : waitTimeout;
        var windows = GetOpenUserWindows(excludeWindowHandle);
        var errors = new List<string>();

        int skipped = windows.Count(static w => w.IsWhitelisted);
        var targets = windows.Where(static w => !w.IsWhitelisted).ToList();

        if (targets.Count == 0)
        {
            return new SoftCloseResult(0, 0, skipped, [], errors);
        }

        _logger.Info(nameof(WindowManagerService), $"Мягкое закрытие: отправка WM_CLOSE для {targets.Count} окон (пропущено по whitelist: {skipped}).");

        int sent = 0;
        var sentTargets = new List<WindowEntry>(targets.Count);

        foreach (var win in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!NativeWindowMethods.IsWindow(win.Handle))
                continue;

            bool posted = NativeWindowMethods.PostMessage(win.Handle, NativeWindowMethods.WM_CLOSE, 0, 0);
            if (posted)
            {
                sent++;
                sentTargets.Add(win);
            }
            else
            {
                errors.Add($"Не удалось отправить WM_CLOSE окну «{win.Title}» ({win.ProcessName}).");
                sentTargets.Add(win);
            }
        }

        // Poll until all windows close or timeout elapses (3-5 seconds).
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool anyAlive = sentTargets.Any(static w =>
                NativeWindowMethods.IsWindow(w.Handle) && NativeWindowMethods.IsWindowVisible(w.Handle));

            if (!anyAlive)
                break;

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        var hung = sentTargets
            .Where(static w => NativeWindowMethods.IsWindow(w.Handle) && NativeWindowMethods.IsWindowVisible(w.Handle))
            .GroupBy(static w => w.ProcessId)
            .Select(static g => g.First())
            .ToList();

        int closed = Math.Max(0, sentTargets.Count - hung.Count);
        _logger.Info(nameof(WindowManagerService), $"Мягкое закрытие завершено: закрыто {closed}, не ответили/ждут сохранения: {hung.Count}.");

        return new SoftCloseResult(sent, closed, skipped, hung, errors);
    }

    public int MinimizeAllWindowsExcept(nint excludeWindowHandle)
    {
        var openWindows = GetOpenUserWindows(excludeWindowHandle);
        int minimized = 0;

        foreach (var win in openWindows)
        {
            try
            {
                if (win.Handle == 0 || win.Handle == excludeWindowHandle)
                    continue;

                if (!NativeWindowMethods.IsWindow(win.Handle) || !NativeWindowMethods.IsWindowVisible(win.Handle))
                    continue;

                if (NativeWindowMethods.IsIconic(win.Handle))
                    continue;

                if (NativeWindowMethods.ShowWindowAsync(win.Handle, NativeWindowMethods.SW_MINIMIZE))
                    minimized++;
            }
            catch (Exception ex)
            {
                _logger.Warning(nameof(WindowManagerService), $"Не удалось свернуть окно «{win.Title}».", ex);
            }
        }

        if (excludeWindowHandle != 0)
        {
            NativeWindowMethods.SetForegroundWindow(excludeWindowHandle);
        }

        _logger.Info(nameof(WindowManagerService), $"Свёрнуто окон (кроме пульта): {minimized}.");
        return minimized;
    }

    public OperationResult ForceTerminateProcess(int processId, string? displayName = null)
    {
        string name = displayName ?? $"PID {processId}";
        if (_processMonitorService.IsProtectedProcess(processId, name, out var reason))
        {
            return OperationResult.Fail($"Процесс «{name}» защищён: {reason}");
        }

        try
        {
            using var proc = Process.GetProcessById(processId);
            var actualName = proc.ProcessName;
            if (_processMonitorService.IsProtectedProcess(processId, actualName, out reason))
            {
                return OperationResult.Fail($"Процесс «{actualName}» защищён: {reason}");
            }

            proc.Kill(entireProcessTree: true);
            _logger.Info(nameof(WindowManagerService), $"Принудительно завершён процесс {actualName} (PID {processId}).");
            return OperationResult.Ok($"Процесс «{actualName}» принудительно завершён.");
        }
        catch (ArgumentException)
        {
            return OperationResult.Ok($"Процесс «{name}» уже завершён.");
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(WindowManagerService), $"Не удалось завершить процесс {name} (PID {processId}).", ex);
            return OperationResult.Fail($"Нет доступа или ошибка при завершении «{name}»: {ex.Message}", ex);
        }
    }

    public async Task<OperationResult> RestartExplorerAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.Info(nameof(WindowManagerService), "Запрошен перезапуск Проводника (explorer.exe).");

            var explorers = Process.GetProcessesByName("explorer");
            foreach (var proc in explorers)
            {
                try
                {
                    proc.Kill(entireProcessTree: false);
                    proc.WaitForExit(3000);
                }
                catch (Exception ex)
                {
                    _logger.Warning(nameof(WindowManagerService), $"Предупреждение при остановке explorer.exe (PID {proc.Id}).", ex);
                }
                finally
                {
                    proc.Dispose();
                }
            }

            await Task.Delay(700, cancellationToken).ConfigureAwait(false);

            // Windows often auto-restarts explorer.exe; start it explicitly only if none is running.
            var running = Process.GetProcessesByName("explorer");
            bool alreadyRunning = running.Length > 0;
            foreach (var p in running) p.Dispose();

            if (!alreadyRunning)
            {
                var explorerPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "explorer.exe");

                Process.Start(new ProcessStartInfo
                {
                    FileName = explorerPath,
                    UseShellExecute = true
                });
            }

            return OperationResult.Ok(Loc.Pick("Проводник (explorer.exe) перезапущен.", "Windows Explorer (explorer.exe) restarted."));
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(WindowManagerService), "Ошибка перезапуска explorer.exe.", ex);
            return OperationResult.Fail($"Не удалось перезапустить Проводник: {ex.Message}", ex);
        }
    }
}
