using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;

namespace ControlDeck.App.Helpers;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x4344;
    private const uint ModNoRepeat = 0x4000;

    private readonly nint _hwnd;
    private readonly WindowMessageRouter _router;
    private readonly AppLogger _logger;
    private bool _registered;
    private bool _disposed;

    public HotkeyConfig? ActiveHotkey { get; private set; }
    public event EventHandler? Triggered;

    public GlobalHotkeyService(nint hwnd, WindowMessageRouter router, AppLogger logger)
    {
        _hwnd = hwnd;
        _router = router;
        _logger = logger;
        _router.HotkeyPressed += OnHotkeyPressed;
    }

    public OperationResult Register(HotkeyConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Unregister();

        uint modifiers = config.GetModifierFlags();
        uint vk = config.GetVirtualKeyCode();
        if (modifiers == 0)
        {
            return OperationResult.Fail("Глобальный хоткей должен содержать хотя бы один модификатор (Win, Alt, Ctrl или Shift).");
        }

        bool ok = NativeWindowMethods.RegisterHotKey(_hwnd, HotkeyId, modifiers | ModNoRepeat, vk);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            var msg = $"Не удалось зарегистрировать комбинацию {config.FormatDisplay()} (возможно, уже занята другой программой, код {err}).";
            _logger.Warning(nameof(GlobalHotkeyService), msg);
            return OperationResult.Fail(msg);
        }

        _registered = true;
        ActiveHotkey = config.Clone();
        _logger.Info(nameof(GlobalHotkeyService), $"Глобальный хоткей зарегистрирован: {config.FormatDisplay()}");
        return OperationResult.Ok($"Хоткей активен: {config.FormatDisplay()}");
    }

    public void Unregister()
    {
        if (_registered && _hwnd != 0)
        {
            NativeWindowMethods.UnregisterHotKey(_hwnd, HotkeyId);
            _registered = false;
        }
    }

    private void OnHotkeyPressed(object? sender, int id)
    {
        if (id == HotkeyId)
        {
            Triggered?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _router.HotkeyPressed -= OnHotkeyPressed;
        Unregister();
    }
}
