using System.Runtime.InteropServices;
using System.Windows.Interop;
using TempoDesktop.Helpers;

namespace TempoDesktop.Services;

public enum HotkeyRegisterStatus
{
    Disabled,
    Registered,
    InvalidFormat,
    ConflictInUse,
    Failed
}

public sealed class HotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int ErrorHotkeyAlreadyRegistered = 1409;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly IntPtr _hWnd;
    private readonly HwndSource? _hwndSource;
    private readonly Dictionary<int, (string HotkeyStr, Action Action)> _registeredHotkeys = new();
    private int _currentId = 1000;
    private bool _disposed;

    public event Action<string>? HotkeyTriggered;

    public HotkeyManager(IntPtr hWnd)
    {
        _hWnd = hWnd;
        _hwndSource = HwndSource.FromHwnd(_hWnd);
        _hwndSource?.AddHook(HwndHook);
    }

    public HotkeyRegisterStatus RegisterWithStatus(string? hotkeyString, Action callback)
    {
        if (string.IsNullOrWhiteSpace(hotkeyString))
            return HotkeyRegisterStatus.Disabled;

        if (_disposed || _hWnd == IntPtr.Zero)
            return HotkeyRegisterStatus.Failed;

        if (!HotkeyParser.TryParse(hotkeyString, out uint modifiers, out uint vk))
        {
            Console.WriteLine($"[Hotkey] Failed to parse hotkey: {hotkeyString}");
            return HotkeyRegisterStatus.InvalidFormat;
        }

        int id = Interlocked.Increment(ref _currentId);
        bool success = RegisterHotKey(_hWnd, id, modifiers, vk);

        if (success)
        {
            _registeredHotkeys[id] = (hotkeyString, callback);
            Console.WriteLine($"[Hotkey] Registered '{hotkeyString}' (id: {id})");
            return HotkeyRegisterStatus.Registered;
        }

        int err = Marshal.GetLastWin32Error();
        Console.WriteLine($"[Hotkey] RegisterHotKey failed for '{hotkeyString}' (Win32 error: {err})");
        return err == ErrorHotkeyAlreadyRegistered ? HotkeyRegisterStatus.ConflictInUse : HotkeyRegisterStatus.Failed;
    }

    public bool Register(string hotkeyString, Action callback) =>
        RegisterWithStatus(hotkeyString, callback) == HotkeyRegisterStatus.Registered;

    public void UnregisterAll()
    {
        foreach (int id in _registeredHotkeys.Keys)
        {
            try
            {
                UnregisterHotKey(_hWnd, id);
            }
            catch { }
        }
        _registeredHotkeys.Clear();
    }

    private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (_registeredHotkeys.TryGetValue(id, out var entry))
            {
                try
                {
                    entry.Action();
                    HotkeyTriggered?.Invoke(entry.HotkeyStr);
                    handled = true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Hotkey] Error executing callback for id {id}: {ex.Message}");
                }
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        UnregisterAll();
        if (_hwndSource != null)
        {
            try
            {
                _hwndSource.RemoveHook(HwndHook);
            }
            catch { }
        }
    }
}
