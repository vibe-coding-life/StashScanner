using System.Drawing;

namespace StashLens.Recognition;

public sealed record OverlayRect(double Left, double Top, double Width, double Height);
public static class OverlayGeometry
{
    /// <summary>Capture coordinates stay monitor-local, even on negative-origin displays.</summary>
    public static OverlayRect ToDip(Rectangle pixels, double scaleX, double scaleY)
    {
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0)
            throw new ArgumentOutOfRangeException(nameof(scaleX));
        return new((pixels.X + 2) / scaleX, (pixels.Y + 2) / scaleY,
            Math.Max(1, pixels.Width / scaleX - 5), Math.Max(1, pixels.Height / scaleY - 5));
    }
}
