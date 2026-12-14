using System.Windows;
using System.Windows.Threading;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    // Hiding is temporary. Topmost application windows must not cover market controls in the captured pixels.
    private async Task<ScreenCapture> CaptureMarketMonitorAsync(Func<ScreenCapture> capture,CancellationToken cancellation)
    {
        var windows=System.Windows.Application.Current.Windows.Cast<Window>()
            .Where(w=>w!=_kappaOverlay && w.IsVisible && w.WindowState!=WindowState.Minimized).ToArray();
        try
        {
            foreach(var window in windows) window.Hide();
            await Dispatcher.Yield(DispatcherPriority.Render);
            await Task.Delay(160,cancellation);
            cancellation.ThrowIfCancellationRequested();
            return capture();
        }
        finally
        {
            if(!_closing)
                foreach(var window in windows)
                {
                    bool activated=window.ShowActivated;window.ShowActivated=false;
                    try {window.Show();} finally {window.ShowActivated=activated;}
                }
        }
    }
}
