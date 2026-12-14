using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;
using Forms = System.Windows.Forms;

namespace StashLens.Services;

/// <summary>Exclude our windows from one OS capture without hiding, showing or activating them.</summary>
internal static class ItemCapture
{
    internal static ScreenCapture ForegroundMonitor(Window? overlay)
    {
        if (overlay is not { IsVisible: true }) return Capture.ForegroundMonitor();
        using var excluded = ExcludeWindows([overlay]);
        if (excluded.Changed) DwmFlush();
        return Capture.ForegroundMonitor();
    }

    internal static ScreenCapture WindowMonitor(nint window)
    {
        using var excluded=ExcludeWindows(System.Windows.Application.Current.Windows.Cast<Window>());
        DwmFlush();
        return Capture.WindowMonitor(window);
    }

    internal static ScreenCapture? AroundCursor(nint window, DrawingPoint cursor)
    {
        var screen = Forms.Screen.FromHandle(window);
        var visible = screen.Bounds;
        if (Native.TryGetWindowBounds(window, out var game)) visible.Intersect(game);
        var bounds = CursorBounds(screen.Bounds, visible, cursor);
        if (bounds.IsEmpty) return null;

        using var excluded = ExcludeWindows(System.Windows.Application.Current.Windows.Cast<Window>(), bounds);
        if (excluded.Changed) DwmFlush();
        return Capture.MonitorRegion(screen, bounds);
    }

    internal static DrawingRect CursorBounds(DrawingRect monitor, DrawingRect visible, DrawingPoint cursor)
    {
        visible.Intersect(monitor);
        if (!visible.Contains(cursor)) return DrawingRect.Empty;
        float scale = StashLens.Recognition.ItemGridGeometry.ScreenScale(monitor.Size);
        int width = Math.Min(visible.Width, (int)Math.Round(564 * scale));
        int height = Math.Min(visible.Height, (int)Math.Round(302 * scale));
        int leftPadding = Math.Min(width / 2, (int)Math.Round(128 * scale));
        // Leave space for a right-hand tooltip. Clamping the rectangle to the
        // window edge gives the same capture more room on the cursor's left.
        return new DrawingRect(Math.Clamp(cursor.X - leftPadding, visible.Left, visible.Right - width),
            Math.Clamp(cursor.Y - height / 2, visible.Top, visible.Bottom - height), width, height);
    }
    internal static nint FindVisibleTarkovWindow()
    {
        nint foreground=Native.GetForegroundWindow();
        if(ItemClickListener.IsTarkovWindow(foreground)&&IsWindowVisible(foreground)&&!IsIconic(foreground))return foreground;
        foreach(var process in System.Diagnostics.Process.GetProcessesByName("EscapeFromTarkov"))
            using(process)
            {
                try {nint window=process.MainWindowHandle;if(window!=0&&IsWindowVisible(window)&&!IsIconic(window))return window;}
                catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception){}
            }
        return 0;
    }
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]private static extern bool IsIconic(nint window);
    private static Restore ExcludeWindows(IEnumerable<Window> windows, DrawingRect? region = null)
    {
        var changed=new List<(nint Handle,uint Previous)>();
        try
        {
            foreach(Window window in windows)
            {
                if(!window.IsVisible||window.WindowState==WindowState.Minimized)continue;
                nint handle=new WindowInteropHelper(window).Handle;if(handle==0)continue;
                if(region is { } area && Native.TryGetWindowBounds(handle,out var own) && !area.IntersectsWith(own))continue;
                if(!GetWindowDisplayAffinity(handle,out uint previous))throw new Win32Exception(Marshal.GetLastWin32Error());
                if(previous==0x11)continue;
                if(!SetWindowDisplayAffinity(handle,0x11))throw new Win32Exception(Marshal.GetLastWin32Error(),$"Windows could not exclude the {AppBranding.DisplayName} window from capture. Minimize the controls and scan again.");
                changed.Add((handle,previous));
            }
            return new Restore(changed);
        }
        catch{new Restore(changed).Dispose();throw;}
    }
    private sealed class Restore(List<(nint Handle,uint Previous)> windows):IDisposable
    {
        internal bool Changed => windows.Count > 0;
        public void Dispose(){foreach(var (handle,previous) in windows)SetWindowDisplayAffinity(handle,previous);}
    }
    [DllImport("user32.dll",SetLastError=true)]private static extern bool SetWindowDisplayAffinity(nint window,uint affinity);
    [DllImport("user32.dll",SetLastError=true)]private static extern bool GetWindowDisplayAffinity(nint window,out uint affinity);
    [DllImport("dwmapi.dll")]private static extern int DwmFlush();
}
