using System.Drawing;
using StashLens.Recognition;

namespace StashLens.Recognition;

/// <summary>
/// Locates Tarkov's repeated inventory slot borders anywhere in a screenshot.
/// Deliberately avoids hard-coded coordinates, monitors, UI scales or exact RGB
/// colours. This is a heuristic: detect slots first; OCR independently decides
/// whether a slot contains confidently identified ammunition.
/// </summary>
public sealed class GridDetector
{
    private readonly record struct Line(int Y, int Start, int End);
    private readonly record struct GridRow(int X, int Y, int CellSize, int Columns, int End);

    public IReadOnlyList<Rectangle> Detect(PixelImage source, CancellationToken cancellation)
    {
        var dense = DetectDense(source, cancellation);
        var sparse = new SparseInventoryDetector().Detect(source, dense, cancellation);
        // A merged two-slot packet has one label and one item identity. Its
        // supported outer rectangle replaces any dense-grid extrapolated halves.
        var cells = dense.Where(cell => !sparse.Any(item => item.Width > item.Height * 1.65
            && Containment(cell, item) > .85)).ToList();
        foreach (var item in sparse)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!cells.Any(cell => SameBounds(cell, item))) cells.Add(item);
        }
        return cells.OrderBy(r => r.Y).ThenBy(r => r.X).ToArray();
    }

    private static bool SameBounds(Rectangle a, Rectangle b)
        => Math.Abs(a.X - b.X) <= 4 && Math.Abs(a.Y - b.Y) <= 4
           && Math.Abs(a.Width - b.Width) <= 6 && Math.Abs(a.Height - b.Height) <= 6
           || IntersectionOverUnion(a, b) > .80;

    private static double IntersectionOverUnion(Rectangle a, Rectangle b)
    {
        var intersection = Rectangle.Intersect(a, b);
        double area = Math.Max(0, intersection.Width) * (double)Math.Max(0, intersection.Height);
        return area / Math.Max(1, (double)a.Width * a.Height + (double)b.Width * b.Height - area);
    }

    private static double Containment(Rectangle inner, Rectangle outer)
    {
        var intersection = Rectangle.Intersect(inner, outer);
        return Math.Max(0, intersection.Width) * (double)Math.Max(0, intersection.Height)
            / Math.Max(1, inner.Width * inner.Height);
    }

    private IReadOnlyList<Rectangle> DetectDense(PixelImage source, CancellationToken cancellation)
    {
        // A screenshot is captured at its native resolution. 35px also permits
        // testing downscaled screenshots and common high-DPI preview images.
        const int minCell = 35;
        const int maxCell = 150;
        const int minSegment = 90;

        int width = source.Width, height = source.Height;
        bool IsGridSeparator(int x, int y)
        {
            int offset = (y * width + x) * 3;
            int r = source.Rgb[offset], g = source.Rgb[offset + 1], b = source.Rgb[offset + 2];
            return r >= 39 && r <= 128
                && b >= r - 5 && g >= r - 5
                && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 27;
        }

        var lines = new List<Line>();
        for (int y = 0; y < height; y++)
        {
            if ((y & 63) == 0) cancellation.ThrowIfCancellationRequested();
            int start = -1;
            for (int x = 0; x <= width; x++)
            {
                bool matches = x < width && IsGridSeparator(x, y);
                if (matches && start < 0) start = x;
                if (!matches && start >= 0)
                {
                    if (x - start >= minSegment && y >= 2 && y + 2 < height)
                    {
                        int checkedPixels = 0, contrastedPixels = 0;
                        for (int xx = start + 2; xx < x - 2; xx += 3)
                        {
                            checkedPixels++;
                            if (source.Luma(xx, y) - Math.Min(source.Luma(xx, y - 2), source.Luma(xx, y + 2)) >= 12)
                                contrastedPixels++;
                        }
                        int lowerLinePixels = 0;
                        for (int xx = start + 2; xx < x - 2; xx += 3)
                            if (IsGridSeparator(xx, y + 1)) lowerLinePixels++;
                        // Two-pixel outer frames use the lower, inner divider.
                        if (contrastedPixels >= checkedPixels * .65 && lowerLinePixels < checkedPixels * .80)
                            lines.Add(new Line(y, start, x - 1));
                    }
                    start = -1;
                }
            }
        }

        var possible = new List<GridRow>();
        for (int i = 0; i < lines.Count; i++)
        {
            if ((i & 63) == 0) cancellation.ThrowIfCancellationRequested();
            for (int j = i + 1; j < lines.Count; j++)
            {
                int cell = lines[j].Y - lines[i].Y;
                if (cell > maxCell) break;
                if (cell < minCell) continue;

                int start = Math.Max(lines[i].Start, lines[j].Start);
                int end = Math.Min(lines[i].End, lines[j].End);
                int span = end - start + 1;
                if (span < 2 * minCell) continue;
                // The screenshot may have been scaled fractionally, so a 7-slot
                // row can be 327px wide with a nominal cell height of 47px.
                int columns = (int)Math.Round(span / (double)cell, MidpointRounding.AwayFromZero);
                if (columns < 2 || columns > 30) continue;
                // Fractional UI resizing and thick outer frames can add more
                // than one pixel per estimated row pitch. Actual dividers below
                // establish the columns; don't reject them on frame width alone.
                if (Math.Abs(span - columns * cell) > Math.Max(8.0, cell * 0.20)) continue;
                // Repeated horizontal UI bars are not inventory. Require actual
                // vertical dividers with local contrast at several row depths.
                int verifiedDividers = 0;
                double pitch = span / (double)columns;
                for (int column = 1; column < columns; column++)
                {
                    int edge = (int)Math.Round(start + column * pitch);
                    int supported = 0;
                    foreach (double fraction in new[] { .30, .55, .78 })
                    {
                        int yy = lines[i].Y + (int)Math.Round(cell * fraction);
                        bool divider = false;
                        int search = Math.Max(3, (int)Math.Round(cell * .08));
                        for (int dx = -search; dx <= search; dx++)
                        {
                            int xx = edge + dx;
                            if (xx < 3 || xx + 3 >= width || yy >= height) continue;
                            int contrast = source.Luma(xx, yy) - Math.Min(source.Luma(xx - 3, yy), source.Luma(xx + 3, yy));
                            if (IsGridSeparator(xx, yy) && contrast >= 6) { divider = true; break; }
                        }
                        if (divider) supported++;
                    }
                    if (supported >= 2) verifiedDividers++;
                }
                if (verifiedDividers < Math.Max(2, (int)Math.Ceiling((columns - 1) * .60))) continue;
                possible.Add(new GridRow(start, lines[i].Y, cell, columns, end));
            }
        }
        if (possible.Count == 0) return Array.Empty<Rectangle>();

        // v0.2.4: Do NOT elect one global slot size. An unrelated panel (or
        // screenshots containing the app UI) may have more votes than the
        // Tarkov grids. The old global vote made a 35px interface pattern
        // override valid 63px ammunition containers elsewhere on the screen.
        // Instead, track independent runs of adjacent rows with stable size,
        // position and column count. This also supports differently scaled
        // containers and mixed-DPI screenshots.
        var candidates = possible
            .Where(r => r.Columns >= 3)
            .OrderBy(r => r.Y)
            .ThenBy(r => r.X)
            .ToList();

        static bool Adjacent(GridRow upper, GridRow lower)
            => Math.Abs(upper.X - lower.X) <= 12
               && Math.Abs((upper.Y + upper.CellSize) - lower.Y) <= 3
               && Math.Abs(upper.CellSize - lower.CellSize) <= Math.Max(2, upper.CellSize * .05)
               && Math.Abs(upper.Columns - lower.Columns) <= 1
               && Math.Abs(upper.End - lower.End) <= Math.Max(15, upper.CellSize / 4);

        // Longest coherent chain starting at each row, built from bottom up.
        // A repeated three-row pattern is much harder to find accidentally
        // in the non-inventory UI than a pair of horizontal separator lines.
        int n = candidates.Count;
        var lengths = new int[n];
        var successor = new int[n];
        Array.Fill(lengths, 1);
        Array.Fill(successor, -1);
        for (int i = n - 1; i >= 0; i--)
        {
            if ((i & 63) == 0) cancellation.ThrowIfCancellationRequested();
            GridRow upper = candidates[i];
            for (int j = i + 1; j < n; j++)
            {
                GridRow lower = candidates[j];
                if (lower.Y > upper.Y + upper.CellSize + 3) break;
                if (!Adjacent(upper, lower)) continue;
                if (lengths[j] + 1 <= lengths[i]) continue;
                lengths[i] = lengths[j] + 1;
                successor[i] = j;
            }
        }

        var cells = new List<Rectangle>();
        foreach (int start in Enumerable.Range(0, n)
            .Where(i => lengths[i] >= 3)
            .OrderByDescending(i => lengths[i])
            .ThenByDescending(i => candidates[i].Columns)
            .ThenBy(i => candidates[i].Y))
        {
            cancellation.ThrowIfCancellationRequested();
            for (int index = start; index >= 0; index = successor[index])
            {
                GridRow row = candidates[index];
                double pitch = (row.End - row.X + 1.0) / row.Columns;
                // Frame thickness belongs to the container, not every tile.
                // Refine the internal vertical dividers instead of distributing
                // those extra pixels across columns (which clipped later labels).
                var edges = new int[row.Columns + 1];
                for (int column = 1; column < row.Columns; column++)
                {
                    int expected = (int)Math.Round(row.X + column * pitch);
                    double bestScore = double.NegativeInfinity;
                    int bestX = expected;
                    int search = Math.Max(3, (int)Math.Round(row.CellSize * .08));
                    for (int xx = expected - search; xx <= expected + search; xx++)
                    {
                        if (xx < 3 || xx + 3 >= width) continue;
                        double score = 0;
                        foreach (double fraction in new[] { .30, .55, .78 })
                        {
                            int yy = row.Y + (int)Math.Round(row.CellSize * fraction);
                            if (IsGridSeparator(xx, yy))
                                score += source.Luma(xx, yy) - Math.Min(source.Luma(xx - 3, yy), source.Luma(xx + 3, yy));
                        }
                        if (score > bestScore) { bestScore = score; bestX = xx; }
                    }
                    edges[column] = bestX;
                }
                var distances = Enumerable.Range(1, row.Columns - 2).Select(c => edges[c + 1] - edges[c]).Order().ToArray();
                int actualPitch = distances[distances.Length / 2];
                edges[0] = edges[1] - actualPitch;
                edges[^1] = edges[^2] + actualPitch;
                for (int column = 0; column < row.Columns; column++)
                {
                    int x = edges[column];
                    int right = edges[column + 1];
                    var cell = new Rectangle(x + 1, row.Y + 1,
                        Math.Max(1, right - x - 1), row.CellSize - 1);
                    if (cell.Left < 0 || cell.Top < 0 || cell.Right > width || cell.Bottom > height)
                        continue;
                    if (cells.Any(existing => Math.Abs(existing.X - cell.X) < 8
                        && Math.Abs(existing.Y - cell.Y) < 6))
                        continue;
                    cells.Add(cell);
                }
            }
        }

        return cells.OrderBy(r => r.Y).ThenBy(r => r.X).ToList();
    }
}
