using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using StashLens.Recognition;

namespace StashLens.Services;

internal static class BitmapPixels
{
    public static Point? FindTraderPriceOrigin(Bitmap source, Point itemCorner, float scale)
    {
        int padding = (int)Math.Ceiling(4 * scale);
        var search = new Rectangle(itemCorner.X - padding, itemCorner.Y - padding,
            padding + (int)Math.Ceiling(40 * scale), padding + (int)Math.Ceiling(24 * scale));
        search.Intersect(new Rectangle(0, 0, source.Width, source.Height));
        if (search.Width == 0 || search.Height == 0) return null;

        using var crop = source.Clone(search, PixelFormat.Format24bppRgb);
        var pixels = Read(crop);
        if (scale != 1)
            pixels = pixels.Resize(Math.Max(1, (int)Math.Round(search.Width / scale)),
                Math.Max(1, (int)Math.Round(search.Height / scale)));
        if (ItemBadgeRegion.TraderPriceOrigin(pixels) is not { } origin) return null;
        return new Point(search.X + (int)Math.Round(origin.X * scale), search.Y + (int)Math.Round(origin.Y * scale));
    }

    public static PixelImage Read(Bitmap source)
    {
        using var bitmap = source.Clone(new Rectangle(0, 0, source.Width, source.Height), PixelFormat.Format24bppRgb);
        var locked = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var rgb = new byte[bitmap.Width * bitmap.Height * 3];
        var row = new byte[Math.Abs(locked.Stride)];
        try
        {
            for (int y = 0; y < bitmap.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(locked.Scan0, y * locked.Stride), row, 0, row.Length);
                for (int x = 0; x < bitmap.Width; x++)
                { int i = (y * bitmap.Width + x) * 3; rgb[i] = row[x * 3 + 2]; rgb[i + 1] = row[x * 3 + 1]; rgb[i + 2] = row[x * 3]; }
            }
        }
        finally { bitmap.UnlockBits(locked); }
        return new(bitmap.Width, bitmap.Height, rgb);
    }
}
