using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WalkMode.App;

/// <summary>
/// Low-level keyboard and mouse hooks. They run on a thread of their own, because Windows delays all
/// input while a hook is busy. Events only count while MSFS is the active window.
/// </summary>
internal sealed class InputHook : IDisposable
{
    private const int WhKeyboardLl = 13, WhMouseLl = 14;
    private const int WmQuit = 0x12, WmKeyDown = 0x100, WmSysKeyDown = 0x104;
    private const int WmMouseMove = 0x200, WmLeftDown = 0x201, WmLeftUp = 0x202;

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    private readonly InputRouter _router;
    private readonly HookProc _keyboard, _mouse; // Kept alive for the native side.
    private readonly Thread _thread;
    private uint _threadId;
    private nint _lastWindow;
    private bool _lastWindowIsSim, _wasLooking;
    private long _settledAt;

    public InputHook(InputRouter router)
    {
        (_router, _keyboard, _mouse) = (router, OnKeyboard, OnMouse);
        using var ready = new ManualResetEventSlim();
        Exception? error = null;
        _thread = new Thread(() =>
        {
            nint keyboard = SetWindowsHookEx(WhKeyboardLl, _keyboard, GetModuleHandle(null), 0);
            nint mouse = SetWindowsHookEx(WhMouseLl, _mouse, GetModuleHandle(null), 0);
            if (keyboard == 0 || mouse == 0) error = new Win32Exception();
            _threadId = GetCurrentThreadId();
            ready.Set();
            if (error == null)
                while (GetMessage(out _, 0, 0, 0) > 0) { }
            if (keyboard != 0) UnhookWindowsHookEx(keyboard);
            if (mouse != 0) UnhookWindowsHookEx(mouse);
        }) { IsBackground = true, Name = "Input", Priority = ThreadPriority.Highest };
        _thread.Start();
        ready.Wait();
        if (error != null) throw error;
    }

    public void Dispose()
    {
        PostThreadMessage(_threadId, WmQuit, 0, 0);
        _thread.Join(1000);
    }

    /// <summary>The MSFS window if it is active, otherwise 0.</summary>
    public static bool SimIsActive => ActiveSimWindow() != 0;

    public static nint ActiveSimWindow()
    {
        nint window = GetForegroundWindow();
        return IsSim(window) ? window : 0;
    }

    private bool SimFocused()
    {
        nint window = GetForegroundWindow();
        if (window != _lastWindow) (_lastWindow, _lastWindowIsSim) = (window, IsSim(window));
        return _lastWindowIsSim;
    }

    private static bool IsSim(nint window)
    {
        if (window == 0) return false;
        GetWindowThreadProcessId(window, out uint id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            return process.ProcessName.StartsWith("FlightSimulator", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    private nint OnKeyboard(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && _router.Key(Marshal.ReadInt32(lParam), wParam is WmKeyDown or WmSysKeyDown, SimFocused()))
            return 1;
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && Handle((int)wParam, lParam)) return 1;
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private bool Handle(int message, nint lParam)
    {
        switch (message)
        {
            case WmLeftDown: return _router.LeftButton(true, SimFocused());
            case WmLeftUp: return _router.LeftButton(false, SimFocused());
            case WmMouseMove:
                bool looking = _router.MouseLook && SimFocused();
                if (looking && !_wasLooking)
                {
                    // The cursor waits under the crosshair, so a click hits what the user looks at.
                    if (GetClientRect(_lastWindow, out var area))
                    {
                        var centre = new Point(area.Right / 2, area.Bottom / 2);
                        ClientToScreen(_lastWindow, ref centre);
                        SetCursorPos(centre.X, centre.Y);
                    }
                    _wasLooking = true;
                    _settledAt = Environment.TickCount64 + 50;
                    return true;
                }
                _wasLooking = looking;
                if (!looking || !GetCursorPos(out var cursor)) return false;
                // Movement from before the cursor went to the centre would turn the head with a jerk.
                if (Environment.TickCount64 < _settledAt) return true;
                // The event is dropped, so the cursor stays put and each event is a pure movement.
                return _router.MouseMove(Marshal.ReadInt32(lParam) - cursor.X, Marshal.ReadInt32(lParam, 4) - cursor.Y, true);
            default: return false;
        }
    }

    /// <summary>Presses Left Shift + C long enough for a sim that reads the keyboard once per frame.</summary>
    public static async Task PressShiftC()
    {
        // Virtual key and scan code: which of the two the sim reads is not documented.
        const ushort shift = 0xA0, shiftScan = 0x2A, c = 0x43, cScan = 0x2E;
        Send(shift, shiftScan, true);
        await Task.Delay(60);
        Send(c, cScan, true);
        await Task.Delay(120);
        Send(c, cScan, false);
        await Task.Delay(60);
        Send(shift, shiftScan, false);
    }

    private static void Send(ushort key, ushort scan, bool down)
    {
        const uint keyboard = 1, keyUp = 2;
        var input = new KeyInput { Type = keyboard, Key = key, Scan = scan, Flags = down ? 0 : keyUp };
        SendInput(1, ref input, Marshal.SizeOf<KeyInput>());
    }

    // INPUT with its keyboard member; the size is that of the largest member.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct KeyInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, ref KeyInput input, int size);
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; public Point(int x, int y) => (X, Y) = (x, y); }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public nint Window; public uint Id; public nint W, L; public uint Time; public Point P; public uint Extra; }

    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32", EntryPoint = "GetMessageW")] private static extern int GetMessage(out Msg message, nint window, uint min, uint max);
    [DllImport("user32", EntryPoint = "PostThreadMessageW")] private static extern bool PostThreadMessage(uint thread, uint message, nint w, nint l);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] public static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32")] public static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
