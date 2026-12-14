using System.Runtime.InteropServices;

namespace StashLens.Services;

internal static class Native
{
    public const int WM_HOTKEY = 0x0312;
    public const int WM_SYSCOMMAND = 0x0112;
    public const int SC_MAXIMIZE = 0xF030;
    public const int HOTKEY_ID = 0x51A5;
    public const int MOD_NOREPEAT = 0x4000;
    public const int MOD_CONTROL = 0x0002;
    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_TRANSPARENT = 0x00000020L;
    public const long WS_EX_LAYERED = 0x00080000L;
    public const long WS_EX_NOACTIVATE = 0x08000000L;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const int WM_NCHITTEST = 0x0084;
    public const int HTTRANSPARENT = -1;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll", SetLastError=true)] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll", SetLastError=true)] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out WindowRect rect);
    [DllImport("user32.dll", SetLastError=true)] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW", SetLastError=true)] private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd,int idx);
    [DllImport("user32.dll", EntryPoint="GetWindowLongW", SetLastError=true)] private static extern int GetWindowLong32(IntPtr hwnd,int idx);
    [DllImport("user32.dll", EntryPoint="SetWindowLongPtrW", SetLastError=true)] private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd,int idx,IntPtr value);
    [DllImport("user32.dll", EntryPoint="SetWindowLongW", SetLastError=true)] private static extern int SetWindowLong32(IntPtr hwnd,int idx,int value);

    public static nint GetExtendedStyle(nint hwnd) => IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd,GWL_EXSTYLE) : new IntPtr(GetWindowLong32(hwnd,GWL_EXSTYLE));
    public static void SetExtendedStyle(nint hwnd, nint style)
    {
        if (IntPtr.Size == 8) SetWindowLongPtr64(hwnd,GWL_EXSTYLE,style);
        else SetWindowLong32(hwnd,GWL_EXSTYLE,style.ToInt32());
    }

    public static bool TryGetWindowBounds(nint window, out System.Drawing.Rectangle bounds)
    {
        if (GetWindowRect(window, out var rect))
        {
            bounds = System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            return true;
        }
        bounds = default;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    public static void DisableMaximize(nint window)
    {
        const int styleIndex = -16;
        const int maximizeBox = 0x00010000;
        const uint frameChanged = 0x0020;
        SetWindowLong32(window, styleIndex, GetWindowLong32(window, styleIndex) & ~maximizeBox);
        SetWindowPos(window, 0, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | frameChanged);
    }

    public static uint KeyCode(string hotkey) => hotkey switch
    {
        "F6" => 0x75, "F7" => 0x76, "F8" => 0x77, "F9" => 0x78,
        "F10" => 0x79, "F11" => 0x7A, "F12" => 0x7B,
        "1" => 0x31, "2" => 0x32, // top-row digits; not numeric keypad
        _ => 0x79
    };
}
