using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using StashLens.Services;
using Forms = System.Windows.Forms;

namespace StashLens;

public partial class MainWindow
{
    private const double CompactWidth = 380;
    private const double OpeningHeight = 620;
    private const double ShortHeight = 320;
    private ScrollViewer[] _windowPages = [];
    private bool _heightFitPending;

    private void InitializeWindowBounds()
    {
        Width = MinWidth = MaxWidth = CompactWidth;
        Height = OpeningHeight;
        MinHeight = ShortHeight;
        _windowPages = [ValueHomePage, HomePage, TraderHomePage, KappaHomePage, SettingsPage, InfoPage];
        foreach (var page in _windowPages) page.ScrollChanged += PageExtentChanged;
        Loaded += (_, _) => QueueHeightFit();
        GoonFooter.SizeChanged += (_, e) => { if (e.HeightChanged) QueueHeightFit(); };
        SourceInitialized += Window_SourceInitialized;
        LocationChanged += (_, _) => QueueHeightFit();
        DpiChanged += (_, _) => QueueHeightFit();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            QueueHeightFit();
        };
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_handle)?.AddHook(WindowProc);
        AppBranding.UseDarkTitleBar(_handle);
        Native.DisableMaximize(_handle);

        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        const uint moveOnly = Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE;
        // Place the hidden window on its startup monitor before measuring its native DPI.
        Native.SetWindowPos(_handle, 0, area.Left, area.Top, 0, 0, moveOnly);
        double scale = CurrentDpiScale();
        FitHeight(area.Height, scale);
        Height = Math.Min(OpeningHeight, MaxHeight);
        int left = area.Left + Math.Max(0, (area.Width - (int)Math.Ceiling(Width * scale)) / 2);
        int top = area.Top + Math.Max(0, (area.Height - (int)Math.Ceiling(Height * scale)) / 2);
        Native.SetWindowPos(_handle, 0, left, top, 0, 0, moveOnly);
    }

    private void PageExtentChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && e.ExtentHeightChange != 0) QueueHeightFit();
    }

    private void QueueHeightFit()
    {
        if (_heightFitPending || _closing) return;
        _heightFitPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            _heightFitPending = false;
            FitCurrentMonitor();
        }, DispatcherPriority.Loaded);
    }

    private void FitCurrentMonitor()
    {
        if (_handle == 0 || _closing || WindowState != WindowState.Normal) return;
        FitHeight(Forms.Screen.FromHandle(_handle).WorkingArea.Height, CurrentDpiScale());
    }

    private double CurrentDpiScale()
    {
        uint dpi = Native.GetDpiForWindow(_handle);
        return dpi == 0 ? 1 : dpi / 96d;
    }

    private void FitHeight(int availablePixels, double dpiScale)
    {
        double limit = Math.Max(1, Math.Floor(availablePixels / dpiScale));
        var tallest = _windowPages.MaxBy(page => page.ExtentHeight);
        if (tallest is { ExtentHeight: > 0 } && ActualHeight > 0 && _windowPages.All(page => page.ViewportHeight > 0))
        {
            // The viewport excludes the caption, navigation and footer.
            double chrome = Math.Max(0, ActualHeight - tallest.ViewportHeight);
            limit = Math.Min(limit, Math.Ceiling(tallest.ExtentHeight + chrome));
        }

        if (MaxHeight == limit) return;
        MinHeight = Math.Min(ShortHeight, limit);
        MaxHeight = limit;
        if (Height > limit || ActualHeight > limit) Height = limit;
    }
}
