using System.Drawing;

namespace StashLens.Recognition;

/// <summary>
/// Complements repeated dense grids with fully visible, closed inventory item
/// rectangles. It needs continuous support on all four sides, so a small grid
/// does not need three rows and covered cells are never extrapolated. Geometry
/// proposes an item crop; the recognizer still establishes ammunition identity.
/// </summary>
public sealed class SparseInventoryDetector
{
    private readonly record struct Line(int Y, int Start, int End);
    private readonly record struct Proposal(Rectangle Bounds, double Support, double Contrast);
    private const int MinPitch = 35;
    private const int MaxPitch = 150;

    public IReadOnlyList<Rectangle> Detect(PixelImage image, IReadOnlyList<Rectangle> dense,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        int width = image.Width, height = image.Height;
        if (width < MinPitch || height < MinPitch) return [];
        int count = checked(width * height);
        var luma = new byte[count];
        var neutral = new byte[count];
        for (int y = 0; y < height; y++)
        {
            if ((y & 63) == 0) cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x, offset = i * 3;
                int r = image.Rgb[offset], g = image.Rgb[offset + 1], b = image.Rgb[offset + 2];
                luma[i] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
                // Fractional resizing can mix a one-pixel border with the dark
                // outside background, leaving a real edge below 39 luminance.
                // Character equipment slots also use brighter olive-grey
                // borders. Four continuous contrasted sides establish the
                // geometry; colour alone must not exclude those inventory cells.
                if (r >= 28 && r <= 180
                    && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 55)
                    neutral[i] = 1;
            }
        }

        // Prefix counts make each complete side check constant-time. Only a
        // separator with local contrast in the appropriate direction votes.
        var horizontal = new int[checked((width + 1) * height)];
        var vertical = new int[checked(width * (height + 1))];
        var horizontalContrast = new byte[count];
        var verticalContrast = new byte[count];
        var lines = new List<Line>();
        const int minimumSegment = MinPitch - 5;
        for (int y = 0; y < height; y++)
        {
            if ((y & 63) == 0) cancellation.ThrowIfCancellationRequested();
            int start = -1, last = -1, votes = 0;
            for (int x = 0; x <= width; x++)
            {
                bool h = false;
                if (x < width)
                {
                    int i = y * width + x;
                    int hc = neutral[i] != 0 && y >= 2 && y + 2 < height
                        ? Math.Max(0, luma[i] - Math.Min(luma[i - width * 2], luma[i + width * 2])) : 0;
                    int vc = neutral[i] != 0 && x >= 2 && x + 2 < width
                        ? Math.Max(0, luma[i] - Math.Min(luma[i - 2], luma[i + 2])) : 0;
                    h = hc >= 6;
                    bool v = vc >= 6;
                    horizontalContrast[i] = h ? (byte)hc : (byte)0;
                    verticalContrast[i] = v ? (byte)vc : (byte)0;
                    horizontal[y * (width + 1) + x + 1] = horizontal[y * (width + 1) + x] + (h ? 1 : 0);
                    vertical[(y + 1) * width + x] = vertical[y * width + x] + (v ? 1 : 0);
                }
                if (h)
                {
                    if (start < 0) start = x;
                    last = x; votes++;
                }
                // Small gaps accommodate corners, antialiasing and fractional
                // resizing without turning disconnected UI bars into borders.
                if (start >= 0 && (x == width || x - last > 2))
                {
                    int length = last - start + 1;
                    if (length >= minimumSegment && votes >= length * .72)
                        lines.Add(new(y, start, last));
                    start = -1; last = -1; votes = 0;
                }
            }
        }
        // Extremely noisy images are not reliable geometry. Bound the proposal
        // work rather than spending unbounded time on arbitrary pixel patterns.
        if (lines.Count > 12000) return [];

        double HorizontalSupport(int y, int left, int right)
        {
            int from = Math.Clamp(left + 3, 0, width), to = Math.Clamp(right - 2, 0, width);
            return to <= from ? 0 : (horizontal[y * (width + 1) + to]
                - horizontal[y * (width + 1) + from]) / (double)(to - from);
        }
        double VerticalSupport(int x, int top, int bottom)
        {
            int from = Math.Clamp(top + 3, 0, height), to = Math.Clamp(bottom - 2, 0, height);
            return to <= from ? 0 : (vertical[to * width + x] - vertical[from * width + x]) / (double)(to - from);
        }

        double HorizontalStrength(int y, int left, int right)
        {
            int from = Math.Clamp(left + 3, 0, width), to = Math.Clamp(right - 2, 0, width);
            double sum = 0;
            for (int x = from; x < to; x++) sum += horizontalContrast[y * width + x];
            return to <= from ? 0 : sum / (to - from);
        }
        double VerticalStrength(int x, int top, int bottom)
        {
            int from = Math.Clamp(top + 3, 0, height), to = Math.Clamp(bottom - 2, 0, height);
            double sum = 0;
            for (int y = from; y < to; y++) sum += verticalContrast[y * width + x];
            return to <= from ? 0 : sum / (to - from);
        }

        var pitches = dense.Select(r => r.Height + 1).Distinct().ToArray();
        var proposals = new List<Proposal>();
        int examinedPairs = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            Line upper = lines[i];
            for (int j = i + 1; j < lines.Count; j++)
            {
                Line lower = lines[j];
                int pitch = lower.Y - upper.Y;
                if (pitch > MaxPitch) break;
                if (pitch < MinPitch) continue;
                int leftLimit = Math.Max(upper.Start, lower.Start) - 3;
                int rightLimit = Math.Min(upper.End, lower.End) + 3;
                if (rightLimit - leftLimit < pitch * .86) continue;
                if (++examinedPairs > 200000) return Finish(proposals);
                // Matching a separately detected dense pitch supports fractional
                // frame offsets. Standalone squares infer their pitch locally.
                bool anchored = pitches.Any(p => Math.Abs(p - pitch) <= Math.Max(3, pitch * .06));
                double requiredSupport = anchored ? .72 : .82;
                var edges = new List<int>();
                var strengths = new List<double>();
                int lastEdgePixel = -10;
                for (int x = Math.Max(2, leftLimit); x <= Math.Min(width - 3, rightLimit); x++)
                {
                    if (VerticalSupport(x, upper.Y, lower.Y) < requiredSupport) continue;
                    // A border's faint background halo must not trim a column
                    // of the item sprite. Pick the strongest directional edge
                    // in each nearby group, rather than its rightmost pixel.
                    double strength = VerticalStrength(x, upper.Y, lower.Y);
                    if (edges.Count > 0 && x - lastEdgePixel <= 2)
                    {
                        if (strength >= strengths[^1]) { edges[^1] = x; strengths[^1] = strength; }
                    }
                    else { edges.Add(x); strengths.Add(strength); }
                    lastEdgePixel = x;
                }
                for (int a = 0; a < edges.Count; a++)
                    for (int b = a + 1; b < edges.Count; b++)
                    {
                        int span = edges[b] - edges[a];
                        if (span > pitch * 2.13) break;
                        bool square = Math.Abs(span - pitch) <= Math.Max(5, pitch * .10);
                        bool wide = Math.Abs(span - pitch * 2) <= Math.Max(6, pitch * .12);
                        if (!square && !wide) continue;
                        double top = HorizontalSupport(upper.Y, edges[a], edges[b]);
                        double bottom = HorizontalSupport(lower.Y, edges[a], edges[b]);
                        if (top < requiredSupport || bottom < requiredSupport) continue;
                        // A rectangle enclosing several genuine slots is a
                        // container, not one ammunition item. A continuously
                        // supported interior vertical side proves that split.
                        int inset = Math.Max(6, (int)Math.Round(pitch * .20));
                        if (edges.Skip(a + 1).Take(b - a - 1)
                            .Any(x => x > edges[a] + inset && x < edges[b] - inset)) continue;
                        if (wide || square)
                        {
                            // Adjacent real slots must remain separate. Only a
                            // wide item that erased its inner divider is merged.
                            int middle = (edges[a] + edges[b]) / 2;
                            int tolerance = Math.Max(3, (int)Math.Round(pitch * .06));
                            bool divided = false;
                            for (int x = middle - tolerance; x <= middle + tolerance; x++)
                                if (VerticalSupport(x, upper.Y, lower.Y) >= .55) { divided = true; break; }
                            if (wide && divided) continue;
                            if (square)
                            {
                                bool doubledKnownPitch = pitches.Any(p => Math.Abs(pitch - 2 * p) <= Math.Max(10, p * .20));
                                bool horizontallyDivided = false;
                                int middleY = (upper.Y + lower.Y) / 2;
                                for (int y = middleY - tolerance; y <= middleY + tolerance; y++)
                                    if (HorizontalSupport(y, edges[a], edges[b]) >= .55) { horizontallyDivided = true; break; }
                                if (doubledKnownPitch && (divided || horizontallyDivided)
                                    || divided && horizontallyDivided) continue;
                            }
                        }
                        var bounds = new Rectangle(edges[a] + 1, upper.Y + 1, span - 1, pitch - 1);
                        if (bounds.Right >= width || bounds.Bottom >= height) continue;
                        double support = Math.Min(Math.Min(top, bottom),
                            Math.Min(VerticalSupport(edges[a], upper.Y, lower.Y), VerticalSupport(edges[b], upper.Y, lower.Y)));
                        double contrast = (HorizontalStrength(upper.Y, edges[a], edges[b])
                            + HorizontalStrength(lower.Y, edges[a], edges[b]) + strengths[a] + strengths[b]) / 4;
                        proposals.Add(new(bounds, support, contrast));
                        if (proposals.Count >= 24000) return Finish(proposals);
                    }
            }
        }
        return Finish(proposals);
    }

    private static IReadOnlyList<Rectangle> Finish(List<Proposal> proposals)
    {
        var output = new List<Proposal>();
        var maximumSupport = new List<double>();
        var bins = new Dictionary<(int X, int Y), List<int>>();
        foreach (var proposal in proposals.OrderByDescending(p => p.Support).ThenBy(p => p.Bounds.Width * p.Bounds.Height))
        {
            var bounds = proposal.Bounds;
            int bx = bounds.X / 5, by = bounds.Y / 5;
            int duplicate = -1;
            for (int y = by - 1; y <= by + 1 && duplicate < 0; y++)
                for (int x = bx - 1; x <= bx + 1 && duplicate < 0; x++)
                    if (bins.TryGetValue((x, y), out var neighbours))
                        foreach (int index in neighbours)
                        {
                            var r = output[index].Bounds;
                            if (Math.Abs(r.X - bounds.X) <= 4 && Math.Abs(r.Y - bounds.Y) <= 4
                                && Math.Abs(r.Width - bounds.Width) <= 6 && Math.Abs(r.Height - bounds.Height) <= 6)
                            { duplicate = index; break; }
                        }
            int selected;
            if (duplicate >= 0)
            {
                // Nearly equally complete four-sided candidates should favour
                // the real contrasted frame over a smaller flat-body artifact.
                // Keep the group's best support as the reference, so successive
                // replacements cannot gradually relax its completeness.
                if (proposal.Support < maximumSupport[duplicate] - .08
                    || proposal.Contrast <= output[duplicate].Contrast) continue;
                output[duplicate] = proposal;
                selected = duplicate;
            }
            else
            {
                selected = output.Count;
                output.Add(proposal);
                maximumSupport.Add(proposal.Support);
            }
            if (!bins.TryGetValue((bx, by), out var bin)) bins[(bx, by)] = bin = [];
            if (!bin.Contains(selected)) bin.Add(selected);
        }
        return output.Select(p => p.Bounds).OrderBy(r => r.Y).ThenBy(r => r.X).ToArray();
    }
}
