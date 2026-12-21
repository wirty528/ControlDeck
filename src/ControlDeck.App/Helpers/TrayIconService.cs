using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using Microsoft.Win32;

namespace ControlDeck.App.Helpers;

public sealed class TrayIconService : IDisposable
{
    private const uint TrayIconId = 1001;
    private const nuint MenuToggleId = 1;
    private const nuint MenuCancelTimerId = 2;
    private const nuint MenuToggleCaffeineId = 3;
    private const nuint MenuCancelSmartShutdownId = 4;
    private const nuint MenuExitId = 5;

    private readonly nint _hwnd;
    private readonly WindowMessageRouter _router;
    private readonly AppLogger _logger;
    private readonly string _iconPath;

    private nint _hIcon;
    private bool _added;
    private bool _disposed;
    private string _currentTooltip = "Пульт управления";

    public Func<bool>? IsWindowVisibleProvider { get; set; }
    public Func<bool>? IsTimerActiveProvider { get; set; }
    public Func<string?>? ActiveTimerSummaryProvider { get; set; }
    public Func<bool>? IsSmartShutdownArmedProvider { get; set; }
    public Func<bool>? IsCaffeineActiveProvider { get; set; }

    public event EventHandler? ToggleWindowRequested;
    public event EventHandler? CancelTimerRequested;
    public event EventHandler? CancelSmartShutdownRequested;
    public event EventHandler? ToggleCaffeineRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService(nint hwnd, WindowMessageRouter router, AppLogger logger, string iconPath)
    {
        _hwnd = hwnd;
        _router = router;
        _logger = logger;
        _iconPath = iconPath;

        TryEnableDarkNativeMenus();
        _router.TrayMessageReceived += OnTrayMessage;
        _router.TaskbarRecreated += OnTaskbarRecreated;

        LoadTrayIconHandle();
        AddTrayIcon();
        ScheduleTrayIconPromotion();
    }

    /// <summary>
    /// Ensures the tray icon is promoted (always visible next to Windows 11 clock/volume/battery
    /// instead of hidden in the ^ overflow menu) via HKCU\Control Panel\NotifyIconSettings.
    /// </summary>
    public bool TryPromoteTrayIcon()
    {
        try
        {
            const string basePath = @"Control Panel\NotifyIconSettings";
            using var baseKey = Registry.CurrentUser.OpenSubKey(basePath, writable: false);
            if (baseKey is null)
                return false;

            string currentExeName = Path.GetFileName(Environment.ProcessPath ?? "ControlDeck.App.exe");
            bool promotedAny = false;

            foreach (var subName in baseKey.GetSubKeyNames())
            {
                try
                {
                    using var sub = Registry.CurrentUser.OpenSubKey($@"{basePath}\{subName}", writable: true);
                    var exePath = sub?.GetValue("ExecutablePath") as string;
                    if (!string.IsNullOrEmpty(exePath) &&
                        exePath.EndsWith(currentExeName, StringComparison.OrdinalIgnoreCase))
                    {
                        var current = sub!.GetValue("IsPromoted");
                        if (current is not int val || val != 1)
                        {
                            sub.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                            _logger.Info(nameof(TrayIconService), $"Значок закреплён в видимой области трея Windows 11 ({subName}).");
                        }
                        promotedAny = true;
                    }
                }
                catch
                {
                    // Skip unreadable subkeys.
                }
            }

            return promotedAny;
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(TrayIconService), "Не удалось обновить IsPromoted в NotifyIconSettings.", ex);
            return false;
        }
    }

    private void ScheduleTrayIconPromotion()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (!TryPromoteTrayIcon())
                {
                    await Task.Delay(1500).ConfigureAwait(false);
                    TryPromoteTrayIcon();
                }
            }
            catch
            {
                // Ignore background promotion failure.
            }
        });
    }

    public void UpdateTooltip(string tooltip)
    {
        if (_disposed) return;

        var safeTip = string.IsNullOrWhiteSpace(tooltip) ? "Пульт управления" : tooltip.Trim();
        if (safeTip.Length > 127)
            safeTip = safeTip[..127];

        _currentTooltip = safeTip;
        if (!_added) return;

        var data = CreateNotifyIconData(NativeWindowMethods.NIF_TIP);
        data.szTip = _currentTooltip;
        NativeWindowMethods.ShellNotifyIcon(NativeWindowMethods.NIM_MODIFY, ref data);
    }

    private void LoadTrayIconHandle()
    {
        if (_hIcon != 0)
        {
            NativeWindowMethods.DestroyIcon(_hIcon);
            _hIcon = 0;
        }

        if (File.Exists(_iconPath))
        {
            _hIcon = NativeWindowMethods.LoadImage(
                0,
                _iconPath,
                NativeWindowMethods.IMAGE_ICON,
                0,
                0,
                NativeWindowMethods.LR_LOADFROMFILE | NativeWindowMethods.LR_DEFAULTSIZE);
        }
    }

    private void AddTrayIcon()
    {
        var data = CreateNotifyIconData(
            NativeWindowMethods.NIF_MESSAGE | NativeWindowMethods.NIF_ICON | NativeWindowMethods.NIF_TIP);
        data.uCallbackMessage = WindowMessageRouter.TrayCallbackMessage;
        data.hIcon = _hIcon;
        data.szTip = _currentTooltip;

        _added = NativeWindowMethods.ShellNotifyIcon(NativeWindowMethods.NIM_ADD, ref data);
        if (!_added)
        {
            _logger.Warning(nameof(TrayIconService), $"Shell_NotifyIcon(NIM_ADD) вернул false (Win32={Marshal.GetLastWin32Error()}).");
        }
    }

    private void OnTaskbarRecreated(object? sender, EventArgs e)
    {
        _logger.Info(nameof(TrayIconService), "Обнаружен перезапуск панели задач — восстановление иконки в трее.");
        _added = false;
        AddTrayIcon();
    }

    private void OnTrayMessage(object? sender, uint mouseMessage)
    {
        if (mouseMessage == NativeWindowMethods.WM_LBUTTONUP)
        {
            ToggleWindowRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (mouseMessage is NativeWindowMethods.WM_RBUTTONUP or NativeWindowMethods.WM_CONTEXTMENU)
        {
            ShowContextMenu();
        }
    }

    private void ShowContextMenu()
    {
        nint hMenu = NativeWindowMethods.CreatePopupMenu();
        if (hMenu == 0) return;

        try
        {
            bool visible = IsWindowVisibleProvider?.Invoke() ?? false;
            bool timerActive = IsTimerActiveProvider?.Invoke() ?? false;
            string? timerSummary = ActiveTimerSummaryProvider?.Invoke();
            bool smartArmed = IsSmartShutdownArmedProvider?.Invoke() ?? false;
            bool caffeineActive = IsCaffeineActiveProvider?.Invoke() ?? false;

            NativeWindowMethods.AppendMenu(
                hMenu,
                NativeWindowMethods.MF_STRING,
                MenuToggleId,
                visible
                    ? Loc.Pick("Скрыть Пульт управления", "Hide Control Deck")
                    : Loc.Pick("Открыть Пульт управления", "Open Control Deck"));

            NativeWindowMethods.AppendMenu(hMenu, NativeWindowMethods.MF_SEPARATOR, 0, null);

            if (smartArmed)
            {
                NativeWindowMethods.AppendMenu(hMenu, NativeWindowMethods.MF_STRING, MenuCancelSmartShutdownId,
                    Loc.Pick("Отменить умное выключение", "Cancel smart shutdown"));
            }

            if (timerActive)
            {
                string label = string.IsNullOrWhiteSpace(timerSummary)
                    ? Loc.Pick("Отменить активный таймер", "Cancel active timer")
                    : Loc.Pick($"Отменить таймер ({timerSummary})", $"Cancel timer ({timerSummary})");
                NativeWindowMethods.AppendMenu(hMenu, NativeWindowMethods.MF_STRING, MenuCancelTimerId, label);
            }

            uint caffeineFlags = NativeWindowMethods.MF_STRING | (caffeineActive ? NativeWindowMethods.MF_CHECKED : 0u);
            NativeWindowMethods.AppendMenu(hMenu, caffeineFlags, MenuToggleCaffeineId,
                Loc.Pick("Не уходить в сон (Caffeine)", "Keep awake (Caffeine)"));

            NativeWindowMethods.AppendMenu(hMenu, NativeWindowMethods.MF_SEPARATOR, 0, null);
            NativeWindowMethods.AppendMenu(hMenu, NativeWindowMethods.MF_STRING, MenuExitId, Loc.Pick("Выход", "Exit"));

            NativeWindowMethods.GetCursorPos(out var pt);
            NativeWindowMethods.SetForegroundWindow(_hwnd);

            uint cmd = NativeWindowMethods.TrackPopupMenuEx(
                hMenu,
                NativeWindowMethods.TPM_RIGHTBUTTON | NativeWindowMethods.TPM_RETURNCMD | NativeWindowMethods.TPM_NONOTIFY | NativeWindowMethods.TPM_BOTTOMALIGN,
                pt.X,
                pt.Y,
                _hwnd,
                0);

            switch ((nuint)cmd)
            {
                case MenuToggleId:
                    ToggleWindowRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case MenuCancelTimerId:
                    CancelTimerRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case MenuCancelSmartShutdownId:
                    CancelSmartShutdownRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case MenuToggleCaffeineId:
                    ToggleCaffeineRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case MenuExitId:
                    ExitRequested?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
        finally
        {
            NativeWindowMethods.DestroyMenu(hMenu);
        }
    }

    private NativeWindowMethods.NOTIFYICONDATAW CreateNotifyIconData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NativeWindowMethods.NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = TrayIconId,
        uFlags = flags,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private static void TryEnableDarkNativeMenus()
    {
        try
        {
            // 1 = AllowDark (follows Windows 11 system theme for Win32 context menus).
            NativeWindowMethods.SetPreferredAppMode(1);
            NativeWindowMethods.FlushMenuThemes();
        }
        catch
        {
            // Optional uxtheme enhancement — ignore on unsupported builds.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _router.TrayMessageReceived -= OnTrayMessage;
        _router.TaskbarRecreated -= OnTaskbarRecreated;

        if (_added)
        {
            var data = CreateNotifyIconData(0);
            NativeWindowMethods.ShellNotifyIcon(NativeWindowMethods.NIM_DELETE, ref data);
            _added = false;
        }

        if (_hIcon != 0)
        {
            NativeWindowMethods.DestroyIcon(_hIcon);
            _hIcon = 0;
        }
    }
}
