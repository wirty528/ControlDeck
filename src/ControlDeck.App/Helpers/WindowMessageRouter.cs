using ControlDeck.Core.Interop;

namespace ControlDeck.App.Helpers;

/// <summary>
/// Safely subclasses a WinUI 3 Window HWND to handle WM_HOTKEY, tray callbacks, and TaskbarCreated.
/// </summary>
public sealed class WindowMessageRouter : IDisposable
{
    private const nuint SubclassId = 0x4344_0001; // "CD" + 1
    public const uint TrayCallbackMessage = NativeWindowMethods.WM_USER + 0x101;

    private readonly nint _hwnd;
    private readonly uint _taskbarCreatedMessage;
    private readonly NativeWindowMethods.SubclassProc _subclassProc;
    private bool _attached;
    private bool _disposed;

    public event EventHandler<int>? HotkeyPressed;
    public event EventHandler<uint>? TrayMessageReceived;
    public event EventHandler? TaskbarRecreated;

    public WindowMessageRouter(nint hwnd)
    {
        _hwnd = hwnd;
        _taskbarCreatedMessage = NativeWindowMethods.RegisterWindowMessage("TaskbarCreated");
        _subclassProc = WndProc;
        _attached = NativeWindowMethods.SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
    }

    private nint WndProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == NativeWindowMethods.WM_HOTKEY)
        {
            HotkeyPressed?.Invoke(this, unchecked((int)wParam));
            return 0;
        }

        if (uMsg == TrayCallbackMessage)
        {
            uint mouseMsg = unchecked((uint)((long)lParam & 0xFFFF));
            TrayMessageReceived?.Invoke(this, mouseMsg);
            return 0;
        }

        if (_taskbarCreatedMessage != 0 && uMsg == _taskbarCreatedMessage)
        {
            TaskbarRecreated?.Invoke(this, EventArgs.Empty);
        }

        return NativeWindowMethods.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_attached && _hwnd != 0)
        {
            NativeWindowMethods.RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
            _attached = false;
        }
    }
}
