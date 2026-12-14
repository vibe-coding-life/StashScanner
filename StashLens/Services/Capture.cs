using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace StashLens.Services;

public sealed class ScreenCapture : IDisposable
{
    public DateTimeOffset CapturedAt {get;}=DateTimeOffset.UtcNow;
    public Bitmap Image { get; }
    public Rectangle Bounds { get; }
    public Rectangle MonitorBounds { get; }
    public string MonitorDevice { get; }

    public ScreenCapture(Bitmap image, Rectangle bounds, string monitorDevice, Rectangle? monitorBounds = null)
        => (Image, Bounds, MonitorDevice, MonitorBounds) = (image, bounds, monitorDevice, monitorBounds ?? bounds);

    public void Dispose() => Image.Dispose();

    public BitmapImage AsBitmapImage()
    {
        using var stream = new MemoryStream();
        Image.Save(stream, ImageFormat.Png);
        stream.Position = 0;
        var result = new BitmapImage();
        result.BeginInit();
        result.CacheOption = BitmapCacheOption.OnLoad;
        result.StreamSource = stream;
        result.EndInit();
        result.Freeze();
        return result;
    }
}

public static class Capture
{
    // Only the monitor holding the current foreground window is read.
    // No game process, memory or graphics APIs are accessed.
    public static ScreenCapture ForegroundMonitor()
        =>WindowMonitor(Native.GetForegroundWindow());
    public static ScreenCapture WindowMonitor(nint window)
    {
        var screen = Forms.Screen.FromHandle(window);
        return MonitorRegion(screen, screen.Bounds);
    }

    internal static ScreenCapture MonitorRegion(Forms.Screen screen, Rectangle bounds)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var g = Graphics.FromImage(bitmap);
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            return new ScreenCapture(bitmap, bounds, screen.DeviceName, screen.Bounds);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public static ScreenCapture FromFile(string file)
    {
        using var loaded = new Bitmap(file);
        var bitmap = new Bitmap(loaded);
        return new ScreenCapture(bitmap,new Rectangle(0,0,bitmap.Width,bitmap.Height),"[TEST IMAGE]");
    }
}
