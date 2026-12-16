using System.Buffers;
using System.Drawing;

namespace StashLens.Recognition;

/// <summary>Measures closed inventory tiles from the separators visible in the capture.</summary>
public static class ItemGridGeometry
{
    public const int SlotPixels = 63;

    public static float ScreenScale(Size monitor)
    {
        // The interface scales to fit a 16:9 viewport within the monitor.
        double viewportHeight = Math.Min(monitor.Height, monitor.Width * 9d / 16);
        return (float)Math.Clamp(viewportHeight / 1080, .5, 3);
    }

    public static Rectangle CellAt(PixelImage frame, Point cursor, float scale, CancellationToken token)
    {
        var tile = Cells(frame, scale, token).FirstOrDefault(cell => cell.Contains(cursor));
        if (tile.IsEmpty) return tile;

        // A highlighted item can meet an empty slot with a visible colour step
        // instead of a blue-grey separator. Require the step along most of the
        // edge at an observed slot boundary before splitting the rectangle.
        return Narrow(Narrow(tile, vertical: true), vertical: false);

        Rectangle Narrow(Rectangle bounds, bool vertical)
        {
            int start = vertical ? bounds.Left : bounds.Top;
            int end = vertical ? bounds.Right : bounds.Bottom;
            int from = vertical ? bounds.Top : bounds.Left;
            int to = vertical ? bounds.Bottom : bounds.Right;
            int selected = vertical ? cursor.X : cursor.Y;
            float pitch = SlotPixels * scale;
            int inset = Math.Max(3, (int)Math.Round(10 * scale));
            int band = Math.Max(2, (int)Math.Round(4 * scale));
            int tolerance = Math.Max(2, (int)Math.Round(2 * scale));
            int low = start, high = end;
            for (int slot = 1; slot < Math.Round((end - start) / pitch); slot++)
            {
                int nominal = start + (int)Math.Round(slot * pitch);
                int bestAt = 0, bestSupport = 0;
                for (int at = nominal - tolerance; at <= nominal + tolerance; at++)
                {
                    int positive = 0, negative = 0;
                    for (int along = from + inset; along < to - inset; along++)
                    {
                        int before = Light(at - 1, along);
                        int after = Light(at + 1, along);
                        if (Math.Abs(Light(at - band, along) - before) > 12
                            || Math.Abs(Light(at + band, along) - after) > 12) continue;
                        if (before - after >= 31) positive++;
                        if (after - before >= 31) negative++;
                    }
                    int support = Math.Max(positive, negative);
                    if (support > bestSupport)
                    {
                        bestAt = nominal;
                        bestSupport = support;
                    }
                }
                if (bestAt == 0 || bestSupport < .78 * (to - from - 2 * inset)) continue;
                if (selected < bestAt) { high = bestAt; break; }
                low = bestAt;
            }
            return vertical ? Rectangle.FromLTRB(low, from, high, to) : Rectangle.FromLTRB(from, low, to, high);

            int Light(int across, int along) => vertical ? frame.Luma(across, along) : frame.Luma(along, across);
        }
    }

    public static IReadOnlyList<Rectangle> Cells(PixelImage frame, float scale, CancellationToken token)
    {
        int width = frame.Width, height = frame.Height;
        double pitch = SlotPixels * scale;
        int minimumLine = (int)Math.Round(.72 * pitch);
        int maxGap = (int)Math.Ceiling(2 * scale);
        var divider = new byte[width * height];
        var state = new byte[divider.Length];
        for (int y = 0, index = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++, index++)
            {
                int pixel = index * 3;
                int r = frame.Rgb[pixel], g = frame.Rgb[pixel + 1], b = frame.Rgb[pixel + 2];
                // The blue-grey divider remains visible over coloured item tiles.
                // Include its darker antialiased edge and brighter outside frame.
                if (r >= 44 && r <= 102 && g - r is >= 3 and <= 12 && b - g is >= 1 and <= 8)
                    divider[index] = 1;
            }
        }

        MarkRuns(height, width, width, 1);
        MarkRuns(width, height, 1, width);

        // Flood each enclosed region once. An item covering several slots has one
        // continuous interior because the dividers under the item are absent.
        var result = new List<Rectangle>();
        int[] queue = ArrayPool<int>.Shared.Rent(state.Length);
        try
        {
            for (int start = 0; start < state.Length; start++)
            {
                if ((start & 16383) == 0) token.ThrowIfCancellationRequested();
                if (state[start] != 0) continue;
                int count = 0;
                Enqueue(start);
                int left = width, right = 0, top = height, bottom = 0;
                for (int head = 0; head < count; head++)
                {
                    if ((head & 16383) == 0) token.ThrowIfCancellationRequested();
                    int index = queue[head];
                    int y = index / width, x = index - y * width;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                    if (x > 0) Enqueue(index - 1);
                    if (x < width - 1) Enqueue(index + 1);
                    if (y > 0) Enqueue(index - width);
                    if (y < height - 1) Enqueue(index + width);
                }
                // Number the shared separator as the first pixel of each tile.
                int tileWidth = right - left + 2, tileHeight = bottom - top + 2;
                if (left == 0 || top == 0 || right == width - 1 || bottom == height - 1
                    || !FitsGrid(tileWidth) || !FitsGrid(tileHeight))
                    continue;
                int interiorArea = (tileWidth - 1) * (tileHeight - 1);
                if (count < .92 * interiorArea && !HasClosedOutline(left, top, right, bottom, count, interiorArea))
                    continue;
                result.Add(new Rectangle(left - 1, top - 1, tileWidth, tileHeight));

                void Enqueue(int index)
                {
                    if (state[index] != 0) return;
                    state[index] = 2;
                    queue[count++] = index;
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(queue);
        }
        return result;

        bool FitsGrid(int size)
        {
            double slots = Math.Round(size / pitch);
            return slots is >= 1 and <= 16 && Math.Abs(size - slots * pitch) <= Math.Max(3, 5 * scale);
        }

        bool HasClosedOutline(int left, int top, int right, int bottom, int count, int interiorArea)
        {
            // Highlighted item pixels can share the separator colours. Recover
            // the tile only when its four sides close and every missing interior
            // pixel was marked as a divider.
            if (count < .80 * interiorArea) return false;
            int outerLeft = left - 1, outerRight = right + 1;
            int outerTop = top - 1, outerBottom = bottom + 1;
            int horizontalLength = outerRight - outerLeft + 1;
            int verticalLength = outerBottom - outerTop + 1;
            if (!MarkedSpan(outerTop * width + outerLeft, horizontalLength, 1)
                || !MarkedSpan(outerBottom * width + outerLeft, horizontalLength, 1)
                || !MarkedSpan(outerTop * width + outerLeft, verticalLength, width)
                || !MarkedSpan(outerTop * width + outerRight, verticalLength, width))
                return false;

            for (int y = top; y <= bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = left; x <= right; x++)
                    if (state[y * width + x] == 1) count++;
            }
            return count == interiorArea;
        }

        bool MarkedSpan(int start, int length, int stride)
        {
            for (int i = 0; i < length; i++)
                if (state[start + i * stride] != 1) return false;
            return true;
        }

        void MarkRuns(int lines, int length, int across, int along)
        {
            for (int line = 0; line < lines; line++)
            {
                if ((line & 31) == 0) token.ThrowIfCancellationRequested();
                int first = -1, last = -1, origin = line * across;
                for (int step = 0; step <= length; step++)
                {
                    if (step < length && divider[origin + step * along] != 0)
                    {
                        if (first < 0) first = step;
                        last = step;
                    }
                    else if (first >= 0 && (step == length || step - last > maxGap))
                    {
                        if (last - first + 1 >= minimumLine)
                            for (int point = first; point <= last; point++)
                                state[origin + point * along] = 1;
                        first = -1;
                    }
                }
            }
        }
    }
}
