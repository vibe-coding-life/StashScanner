using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Point=System.Drawing.Point;

namespace StashLens.Services;

/// <summary>Passive left-button listener. Never sends input or reads game memory.</summary>
internal sealed class ItemClickListener : IDisposable
{
    private readonly HookProc _callback;
    private nint _hook;
    private readonly Dispatcher _dispatcher;
    private readonly Action<Point,nint,bool> _clicked;
    internal bool Installed=>_hook!=0;
    internal ItemClickListener(Dispatcher dispatcher,Action<Point,nint,bool> clicked)
    {
        _dispatcher=dispatcher;_clicked=clicked;_callback=Receive;
        _hook=SetWindowsHookEx(14,_callback,GetModuleHandle(null),0);
        if(_hook==0)throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    private nint Receive(int code,nint message,nint data)
    {
        if(code>=0&&message==0x202)
        {
            var mouse=Marshal.PtrToStructure<MouseData>(data);
            if((mouse.Flags&1)==0)
            {
                var point=new Point(mouse.X,mouse.Y);nint window=Native.GetForegroundWindow();bool shift=(GetAsyncKeyState(0x10)&0x8000)!=0;
                try{_dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>_clicked(point,window,shift)));}
                catch(InvalidOperationException){}
            }
        }
        return CallNextHookEx(_hook,code,message,data);
    }
    internal static bool CursorVisible
    {
        get{var info=new CursorInfo {Size=Marshal.SizeOf<CursorInfo>()};return GetCursorInfo(ref info)&&(info.Flags&1)!=0;}
    }
    [StructLayout(LayoutKind.Sequential)]private struct CursorInfo{public int Size,Flags;public nint Cursor;public int X,Y;}
    [DllImport("user32.dll")]private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]private static extern bool GetCursorInfo(ref CursorInfo info);
    internal static bool IsTarkovWindow(nint window)
    {
        if(window==0)return false;
        try
        {
            GetWindowThreadProcessId(window,out uint id);
            using var process=Process.GetProcessById(checked((int)id));
            return process.ProcessName.Equals("EscapeFromTarkov",StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception ex) when(ex is ArgumentException or Win32Exception or InvalidOperationException or OverflowException){return false;}
    }
    public void Dispose(){if(_hook!=0){UnhookWindowsHookEx(_hook);_hook=0;}}
    private delegate nint HookProc(int code,nint message,nint data);
    [StructLayout(LayoutKind.Sequential)] private struct MouseData{public int X,Y;public uint MouseDataValue,Flags,Time;public nuint Extra;}
    [DllImport("user32.dll",SetLastError=true)]private static extern nint SetWindowsHookEx(int type,HookProc callback,nint module,uint thread);
    [DllImport("user32.dll")]private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]private static extern nint CallNextHookEx(nint hook,int code,nint message,nint data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]private static extern nint GetModuleHandle(string? module);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint window,out uint process);
}
