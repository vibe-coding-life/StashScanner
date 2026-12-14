using System.Drawing;
namespace StashLens.Services;
public sealed class AutomaticGridDetector
{
    private readonly StashLens.Recognition.GridDetector _core = new();
    public IReadOnlyList<Rectangle> Detect(Bitmap image, CancellationToken cancellation)
        => _core.Detect(BitmapPixels.Read(image), cancellation);
}
