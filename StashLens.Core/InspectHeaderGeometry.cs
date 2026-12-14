using System.Drawing;

namespace StashLens.Recognition;

/// <summary>Locates Inspect titles using the shape and context of the header in the captured pixels.</summary>
public static class InspectHeaderGeometry
{
    public static IReadOnlyList<Rectangle> Titles(PixelImage frame, float scale, CancellationToken token)
    {
        int Distance(double pixels) => Math.Max(1, (int)Math.Round(pixels * scale));
        int width = frame.Width, height = frame.Height;
        int minGlyph = Distance(8), maxGlyph = Distance(17);
        var strokes = new bool[width * height];
        for (int y = 0, p = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++, p++)
            {
                int i = p * 3;
                int r = frame.Rgb[i], g = frame.Rgb[i + 1], b = frame.Rgb[i + 2];
                strokes[p] = Math.Min(r, Math.Min(g, b)) >= 100 && Math.Abs(r - b) <= 42;
            }
        }
        var found = new List<Rectangle>();
        var queue = new Queue<int>();
        // A hollow magnifying-glass glyph is one connected stroke on the bar.
        for (int at = 0; at < strokes.Length; at++)
        {
            if ((at & 16383) == 0) token.ThrowIfCancellationRequested();
            if (!strokes[at]) continue;
            int left = width, right = 0, top = height, bottom = 0;
            Add(at);
            while (queue.TryDequeue(out int p))
            {
                int y = p / width, x = p - y * width;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                for (int yy = Math.Max(0, y - 1); yy <= Math.Min(height - 1, y + 1); yy++)
                    for (int xx = Math.Max(0, x - 1); xx <= Math.Min(width - 1, x + 1); xx++)
                        Add(yy * width + xx);
            }

            int w = right - left + 1, h = bottom - top + 1;
            if (w < minGlyph || w > maxGlyph || h < minGlyph || h > maxGlyph
                || left < Distance(3) || right + Distance(45) >= width
                || top < Distance(2) || bottom + Distance(8) >= height) continue;

            bool Lit(double x, double y) => frame.Luma(left + (int)Math.Round(x * (w - 1)), top + (int)Math.Round(y * (h - 1))) >= 90;
            if (Lit(.34, .37) || Lit(.42, .44) || !Lit(.36, .04) || !Lit(.04, .37)
                || !Lit(.68, .37) || !Lit(.36, .66) || !Lit(.90, .90) || Lit(.06, .88))
                continue;

            int first = right + Distance(2);
            int titleTop = top - Distance(1), titleBottom = bottom + Distance(2);
            int lastInk = first - 1, inkColumns = 0;
            int limit = Math.Min(width - Distance(2), first + Distance(690));
            for (int x = first; x < limit && x - lastInk <= Distance(20); x++)
            {
                // The bar is flat and dark above and below its white caption.
                if (frame.Luma(x, titleTop - 1) > 63 || frame.Luma(x, titleBottom) > 63) break;
                bool ink = false;
                for (int y = titleTop; y < titleBottom && !ink; y++)
                    ink = frame.Luma(x, y) >= 94;
                if (!ink) continue;
                lastInk = x;
                inkColumns++;
            }
            if (inkColumns < Distance(15)) continue;

            // Inspect has a dim category line below the title. A bag header shares
            // the magnifier but has either space or the inventory border there.
            int categoryInk = 0;
            for (int y = bottom + Distance(7); y < Math.Min(height, bottom + Distance(23)); y++)
            {
                int rowInk = 0, dark = 0, bright = 0;
                for (int x = left; x < left + Distance(88) && x < width; x++)
                {
                    int light = frame.Luma(x, y);
                    if (light is >= 46 and <= 118) rowInk++;
                    if (light <= 20) dark++;
                    if (light > 130) bright++;
                }
                if (rowInk >= Distance(4) && dark >= Distance(21) && bright == 0) categoryInk++;
            }
            if (categoryInk < Distance(3)) continue;
            found.Add(Rectangle.FromLTRB(first, titleTop, Math.Min(limit, lastInk + Distance(3)), titleBottom));
        }
        return found;

        void Add(int index)
        {
            if (!strokes[index]) return;
            strokes[index] = false;
            queue.Enqueue(index);
        }
    }
}
