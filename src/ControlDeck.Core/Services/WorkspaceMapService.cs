using System.Diagnostics;
using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class WorkspaceMapService : IWorkspaceMapService
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameInputSinkWindow"
    };

    private readonly AppLogger _logger;

    public WorkspaceMapService(AppLogger logger)
    {
        _logger = logger;
    }

    public static IReadOnlyList<DisplayMonitorInfo> EnumerateMonitors()
    {
        var raw = new List<(bool IsPrimary, int Left, int Top, int Width, int Height)>();

        NativeWindowMethods.EnumDisplayMonitors(
            nint.Zero,
            nint.Zero,
            (nint hMonitor, nint _, ref NativeWindowMethods.RECT _, nint _) =>
            {
                var info = new NativeWindowMethods.MONITORINFO
                {
                    cbSize = (uint)Marshal.SizeOf<NativeWindowMethods.MONITORINFO>()
                };
                if (NativeWindowMethods.GetMonitorInfo(hMonitor, ref info))
                {
                    var r = info.rcMonitor;
                    int w = r.Right - r.Left;
                    int h = r.Bottom - r.Top;
                    if (w > 0 && h > 0)
                    {
                        bool isPrimary = (info.dwFlags & NativeWindowMethods.MONITORINFOF_PRIMARY) != 0;
                        raw.Add((isPrimary, r.Left, r.Top, w, h));
                    }
                }
                return true;
            },
            nint.Zero);

        var ordered = raw
            .OrderByDescending(static m => m.IsPrimary)
            .ThenBy(static m => m.Left)
            .ThenBy(static m => m.Top)
            .Select((m, idx) => new DisplayMonitorInfo(idx + 1, m.IsPrimary, m.Left, m.Top, m.Width, m.Height))
            .ToList();

        return ordered;
    }

    public static string FormatMonitorsSummary(IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        if (monitors.Count == 0)
            return Loc.Pick("1 монитор", "1 display");

        string resList = string.Join(", ", monitors.Select(static m => m.ResolutionText));
        if (Loc.IsRussian)
        {
            string word = GetMonitorWord(monitors.Count);
            return $"{monitors.Count} {word} ({resList})";
        }

        string enWord = monitors.Count == 1 ? "display" : "displays";
        return $"{monitors.Count} {enWord} ({resList})";
    }

    public WorkspaceMapSnapshot GetSnapshot(nint excludeWindowHandle)
    {
        var monitors = EnumerateMonitors();
        var windows = EnumerateVisibleWindows(excludeWindowHandle);
        return new WorkspaceMapSnapshot(monitors, windows);
    }

    public OperationResult MoveWindow(nint handle, int targetLeft, int targetTop)
    {
        if (handle == nint.Zero || !NativeWindowMethods.IsWindow(handle))
            return OperationResult.Fail(Loc.Pick("Окно уже закрыто.", "Window is already closed."));

        try
        {
            if (NativeWindowMethods.IsZoomed(handle))
            {
                NativeWindowMethods.ShowWindowAsync(handle, NativeWindowMethods.SW_RESTORE);
                Thread.Sleep(40);
            }

            bool ok = NativeWindowMethods.SetWindowPos(
                handle,
                nint.Zero,
                targetLeft,
                targetTop,
                0,
                0,
                NativeWindowMethods.SWP_NOSIZE | NativeWindowMethods.SWP_NOZORDER | NativeWindowMethods.SWP_NOACTIVATE);

            return ok
                ? OperationResult.Ok()
                : OperationResult.Fail(Loc.Pick("Не удалось переместить окно (возможно, оно запущено от имени администратора).", "Could not move window (it may be running as administrator)."));
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(WorkspaceMapService), "Ошибка перемещения окна.", ex);
            return OperationResult.Fail(ex.Message, ex);
        }
    }

    public OperationResult SetWindowBounds(nint handle, int targetLeft, int targetTop, int targetWidth, int targetHeight)
    {
        if (handle == nint.Zero || !NativeWindowMethods.IsWindow(handle))
            return OperationResult.Fail(Loc.Pick("Окно уже закрыто.", "Window is already closed."));

        try
        {
            if (NativeWindowMethods.IsZoomed(handle))
            {
                NativeWindowMethods.ShowWindowAsync(handle, NativeWindowMethods.SW_RESTORE);
            }

            int clampedW = Math.Max(260, targetWidth);
            int clampedH = Math.Max(160, targetHeight);

            bool ok = NativeWindowMethods.SetWindowPos(
                handle,
                nint.Zero,
                targetLeft,
                targetTop,
                clampedW,
                clampedH,
                NativeWindowMethods.SWP_NOZORDER | NativeWindowMethods.SWP_NOACTIVATE);

            return ok
                ? OperationResult.Ok()
                : OperationResult.Fail(Loc.Pick("Не удалось изменить размер окна.", "Could not resize window."));
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(WorkspaceMapService), "Ошибка изменения размера окна.", ex);
            return OperationResult.Fail(ex.Message, ex);
        }
    }

    public OperationResult MaximizeWindowOnMonitor(nint handle, DisplayMonitorInfo monitor)
    {
        if (handle == nint.Zero || !NativeWindowMethods.IsWindow(handle))
            return OperationResult.Fail(Loc.Pick("Окно уже закрыто.", "Window is already closed."));

        try
        {
            if (NativeWindowMethods.IsZoomed(handle) || NativeWindowMethods.IsIconic(handle))
            {
                NativeWindowMethods.ShowWindowAsync(handle, NativeWindowMethods.SW_RESTORE);
                Thread.Sleep(55);
            }

            // Place the window inside the target monitor first so SW_MAXIMIZE snaps cleanly to THAT display.
            int safeX = monitor.Left + Math.Min(60, Math.Max(8, monitor.Width / 10));
            int safeY = monitor.Top + Math.Min(60, Math.Max(8, monitor.Height / 10));
            NativeWindowMethods.SetWindowPos(
                handle,
                nint.Zero,
                safeX,
                safeY,
                0,
                0,
                NativeWindowMethods.SWP_NOSIZE | NativeWindowMethods.SWP_NOZORDER | NativeWindowMethods.SWP_NOACTIVATE);

            Thread.Sleep(45);
            bool ok = NativeWindowMethods.ShowWindowAsync(handle, NativeWindowMethods.SW_MAXIMIZE);
            return ok
                ? OperationResult.Ok()
                : OperationResult.Fail(Loc.Pick("Не удалось развернуть окно на весь экран.", "Could not maximize window."));
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(WorkspaceMapService), "Ошибка разворачивания окна на мониторе.", ex);
            return OperationResult.Fail(ex.Message, ex);
        }
    }

    public OperationResult CloseWindow(nint handle)
    {
        if (handle == nint.Zero || !NativeWindowMethods.IsWindow(handle))
            return OperationResult.Ok();

        bool posted = NativeWindowMethods.PostMessage(handle, NativeWindowMethods.WM_CLOSE, 0, 0);
        return posted
            ? OperationResult.Ok()
            : OperationResult.Fail(Loc.Pick("Не удалось закрыть окно.", "Could not close window."));
    }

    public OperationResult FocusWindow(nint handle)
    {
        if (handle == nint.Zero || !NativeWindowMethods.IsWindow(handle))
            return OperationResult.Fail(Loc.Pick("Окно уже закрыто.", "Window is already closed."));

        if (NativeWindowMethods.IsIconic(handle))
            NativeWindowMethods.ShowWindowAsync(handle, NativeWindowMethods.SW_RESTORE);

        NativeWindowMethods.SetForegroundWindow(handle);
        return OperationResult.Ok();
    }

    private List<WorkspaceWindowInfo> EnumerateVisibleWindows(nint excludeWindowHandle)
    {
        var result = new List<WorkspaceWindowInfo>();
        nint shellHwnd = NativeWindowMethods.GetShellWindow();
        int currentPid = Environment.ProcessId;
        int zOrder = 0;

        var titleBuf = new char[256];
        var classBuf = new char[128];
        var pidNameCache = new Dictionary<int, string>();

        NativeWindowMethods.EnumWindows((hWnd, _) =>
        {
            if (hWnd == excludeWindowHandle || hWnd == shellHwnd)
                return true;

            if (!NativeWindowMethods.IsWindowVisible(hWnd) || NativeWindowMethods.IsIconic(hWnd))
                return true;

            // Skip cloaked UWP / virtual-desktop background windows.
            if (NativeWindowMethods.DwmGetWindowAttribute(hWnd, NativeWindowMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 &&
                cloaked != 0)
                return true;

            nint exStyle = NativeWindowMethods.GetWindowLongPtr(hWnd, NativeWindowMethods.GWL_EXSTYLE);
            if ((exStyle & NativeWindowMethods.WS_EX_TOOLWINDOW) != 0 &&
                (exStyle & NativeWindowMethods.WS_EX_APPWINDOW) == 0)
                return true;

            int classLen = NativeWindowMethods.GetClassName(hWnd, classBuf, classBuf.Length);
            if (classLen > 0)
            {
                string className = new string(classBuf, 0, classLen);
                if (IgnoredClasses.Contains(className))
                    return true;
            }

            int titleLen = NativeWindowMethods.GetWindowTextLength(hWnd);
            if (titleLen <= 0)
                return true;

            int copied = NativeWindowMethods.GetWindowText(hWnd, titleBuf, titleBuf.Length);
            string fullTitle = copied > 0 ? new string(titleBuf, 0, copied).Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(fullTitle))
                return true;

            if (!NativeWindowMethods.GetWindowRect(hWnd, out var rect))
                return true;

            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w < 80 || h < 50)
                return true;

            NativeWindowMethods.GetWindowThreadProcessId(hWnd, out uint rawPid);
            int pid = (int)rawPid;
            if (pid == currentPid)
                return true;

            if (!pidNameCache.TryGetValue(pid, out string? procName))
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    procName = p.ProcessName;
                }
                catch
                {
                    procName = string.Empty;
                }
                pidNameCache[pid] = procName;
            }

            string shortTitle = BuildShortLabel(procName, fullTitle);
            bool maximized = NativeWindowMethods.IsZoomed(hWnd);

            result.Add(new WorkspaceWindowInfo(
                Handle: hWnd,
                ProcessId: pid,
                ProcessName: procName,
                ShortTitle: shortTitle,
                FullTitle: fullTitle,
                Left: rect.Left,
                Top: rect.Top,
                Width: w,
                Height: h,
                IsMaximized: maximized,
                ZOrder: zOrder++));

            return result.Count < 18;
        }, nint.Zero);

        return result;
    }

    public static string BuildShortLabel(string processName, string fullTitle)
    {
        if (!string.IsNullOrWhiteSpace(processName))
        {
            string clean = processName.Trim();
            if (clean.Equals("chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
            if (clean.Equals("msedge", StringComparison.OrdinalIgnoreCase)) return "Edge";
            if (clean.Equals("firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
            if (clean.Equals("code", StringComparison.OrdinalIgnoreCase)) return "VS Code";
            if (clean.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return Loc.Pick("Проводник", "Explorer");
            if (clean.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase)) return "Terminal";
            if (clean.Equals("Telegram", StringComparison.OrdinalIgnoreCase)) return "Telegram";
            if (clean.Equals("Discord", StringComparison.OrdinalIgnoreCase)) return "Discord";
            if (clean.Equals("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
            if (clean.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase) || clean.Equals("steam", StringComparison.OrdinalIgnoreCase)) return "Steam";

            return clean.Length <= 14 ? clean : clean[..13] + "…";
        }

        string t = fullTitle.Trim();
        return t.Length <= 14 ? t : t[..13] + "…";
    }

    private static string GetMonitorWord(int count)
    {
        int mod100 = count % 100;
        if (mod100 is >= 11 and <= 14) return "мониторов";
        return (count % 10) switch
        {
            1 => "монитор",
            2 or 3 or 4 => "монитора",
            _ => "мониторов"
        };
    }
}
