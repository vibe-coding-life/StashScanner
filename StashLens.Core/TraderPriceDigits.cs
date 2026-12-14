using System.Drawing;
using System.Globalization;
using System.Numerics;

namespace StashLens.Recognition;

/// <summary>Reads the actual price and quantity glyphs before consulting any prices.</summary>
internal sealed class TraderPriceDigits
{
    private const int GlyphHeight = 8;
    private static readonly int[] AmountThresholds = [122, 137, 152, 167, 182, 197];
    private static readonly int[] QuantityThresholds = [55, 68, 82, 95, 108, 122, 137, 152, 167];
    private readonly DigitTemplate[] _templates;

    private readonly record struct DigitTemplate(int Value, int Width, int Pixels, ulong Ink);

    public TraderPriceDigits(InventoryFontOcr font)
    {
        var templates = new HashSet<DigitTemplate>();
        foreach (var glyph in font.Samples.Where(glyph => glyph.Character[0] is >= '0' and <= '9' && glyph.Width <= 8))
        {
            int pixels = glyph.Ink.Sum(value => (int)value);
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    ulong ink = 0;
                    for (int y = 0; y < GlyphHeight; y++)
                        for (int x = 0; x < glyph.Width; x++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx is >= 0 and < 8 && yy is >= 0 and < GlyphHeight && glyph.Ink[y * glyph.Width + x] != 0)
                                ink |= 1UL << (yy * 8 + xx);
                        }
                    templates.Add(new(glyph.Character[0] - '0', glyph.Width, pixels, ink));
                }
        }
        _templates = templates.ToArray();
    }

    public TraderStackPrice? Read(TraderPriceLabel price, ILabelReader? retry = null, CancellationToken token = default)
    {
        var tile = price.Tile;
        int x = price.BodyOffset.X + 3, y = price.BodyOffset.Y + 3;
        var white = tile.Crop(new(x, y, 11, 15));
        int red = 128, green = 128, blue = 128;
        for (int i = 0; i < white.Rgb.Length; i += 3)
        {
            red = Math.Max(red, white.Rgb[i]);
            green = Math.Max(green, white.Rgb[i + 1]);
            blue = Math.Max(blue, white.Rgb[i + 2]);
        }

        int right = Math.Min(x + 57, tile.Width);
        int? quantity = ReadNumber(tile, new(x + 39, y + 47, right - x - 39, GlyphHeight),
            (red, green, blue), QuantityThresholds, true);
        if (quantity is not int count) return null;

        var amountBounds = new Rectangle(x + 12, y, right - x - 12, GlyphHeight);
        int? amount = retry is null
            ? ReadNumber(tile, amountBounds, (red, green, blue), AmountThresholds, false)
            : ReadNativeAmount(tile, amountBounds, retry, token);
        return amount is int rubles ? new(rubles, count) : null;
    }

    private static int? ReadNativeAmount(PixelImage tile, Rectangle bounds, ILabelReader reader, CancellationToken token)
    {
        if (bounds.Width < 10 || bounds.Right > tile.Width || bounds.Bottom > tile.Height) return null;
        int? Agree(int firstCutoff, int secondCutoff)
        {
            var first = reader.Read(PrepareAmount(tile, bounds, 6, firstCutoff), "component-digits-trader-price-six-line", token);
            var second = reader.Read(PrepareAmount(tile, bounds, 8, secondCutoff), "component-digits-trader-price-eight-line", token);
            string text = (first.RawText ?? first.Text).Trim();
            if (first.Confidence < .75f || second.Confidence < .75f || text != (second.RawText ?? second.Text).Trim()
                || text.Length is < 1 or > 6 || text[0] == '0' || text.Any(c => c is < '0' or > '9')) return null;
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : null;
        }
        return Agree(0, 0) ?? Agree(125, 145);
    }

    private static PixelImage PrepareAmount(PixelImage tile, Rectangle area, int scale, int cutoff)
    {
        const int horizontalMargin = 3, verticalMargin = 4;
        int width = area.Width + horizontalMargin * 2, height = area.Height + verticalMargin * 2;
        var pixels = new byte[width * height * 3];
        Array.Fill(pixels, cutoff == 0 ? (byte)230 : (byte)255);
        for (int y = 0; y < area.Height; y++)
            for (int x = 0; x < area.Width; x++)
            {
                int luma = tile.Luma(area.X + x, area.Y + y);
                int index = ((y + verticalMargin) * width + horizontalMargin + x) * 3;
                pixels[index] = pixels[index + 1] = pixels[index + 2] = cutoff == 0
                    ? (byte)(255 - luma) : luma >= cutoff ? (byte)0 : (byte)255;
            }
        return new PixelImage(width, height, pixels).Resize(width * scale, height * scale);
    }

    private int? ReadNumber(PixelImage tile, Rectangle area, (int Red, int Green, int Blue) white,
        IReadOnlyList<int> thresholds, bool quantity)
    {
        if (area.Width is < 10 or > 62 || area.Right > tile.Width || area.Bottom > tile.Height) return null;
        Span<int> intensities = stackalloc int[area.Width * GlyphHeight];
        for (int y = 0; y < GlyphHeight; y++)
            for (int x = 0; x < area.Width; x++)
            {
                int i = ((area.Y + y) * tile.Width + area.X + x) * 3;
                int r = Math.Min(255, (tile.Rgb[i] * 255 + white.Red / 2) / white.Red);
                int g = Math.Min(255, (tile.Rgb[i + 1] * 255 + white.Green / 2) / white.Green);
                int b = Math.Min(255, (tile.Rgb[i + 2] * 255 + white.Blue / 2) / white.Blue);
                int low = Math.Min(r, Math.Min(g, b));
                // The quantity sits in the lower-right corner. Blue keeps its
                // pale strokes separate from the yellow edge of a highlight.
                intensities[y * area.Width + x] = quantity ? b
                    : Math.Max(r, Math.Max(g, b)) - low <= 50 ? low : 0;
            }

        var votes = new Dictionary<int, int>();
        Span<ulong> mask = stackalloc ulong[GlyphHeight];
        foreach (int threshold in thresholds)
        {
            mask.Clear();
            ulong columns = 0;
            for (int y = 0; y < GlyphHeight; y++)
                for (int x = 0; x < area.Width; x++)
                    if (intensities[y * area.Width + x] >= threshold)
                    {
                        mask[y] |= 1UL << x;
                        columns |= 1UL << x;
                    }

            // A complete blank count area represents a singleton. A faint,
            // partial or unreadable count is never interpreted as one round.
            if (columns == 0 && threshold == thresholds[0] && quantity)
                return area.Width >= 17 ? 1 : null;
            if (columns == 0 || mask.Contains(0UL)) continue;
            int? value = ReadGlyphs(mask, columns, quantity);
            if (value is int number)
                votes[number] = votes.GetValueOrDefault(number) + 1;
        }
        var ranked = votes.OrderByDescending(pair => pair.Value).Take(2).ToArray();
        return ranked.Length > 0 && ranked[0].Value >= 2 && (ranked.Length == 1 || ranked[0].Value > ranked[1].Value)
            ? ranked[0].Key : null;
    }

    private int? ReadGlyphs(ReadOnlySpan<ulong> mask, ulong columns, bool quantity)
    {
        int number = 0, count = 0;
        Span<double> scores = stackalloc double[10];
        while (columns != 0)
        {
            int start = BitOperations.TrailingZeroCount(columns);
            int width = BitOperations.TrailingZeroCount(~(columns >> start));
            if (width > 7 || ++count > (quantity ? 3 : 6)) return null;
            ulong range = (1UL << width) - 1;
            columns &= ~(range << start);
            ulong glyph = 0;
            for (int y = 0; y < GlyphHeight; y++)
                glyph |= ((mask[y] >> start) & range) << (y * 8);
            int pixels = BitOperations.PopCount(glyph);
            scores.Clear();
            foreach (var template in _templates)
                if (Math.Abs(width - template.Width) <= 2)
                    scores[template.Value] = Math.Max(scores[template.Value],
                        2d * BitOperations.PopCount(glyph & template.Ink) / (pixels + template.Pixels));

            int best = 0;
            double runner = 0;
            for (int digit = 1; digit <= 9; digit++)
            {
                if (scores[digit] > scores[best]) { runner = scores[best]; best = digit; }
                else runner = Math.Max(runner, scores[digit]);
            }
            if (scores[best] < (quantity ? .80 : .76) || scores[best] - runner < .02 || (count == 1 && best == 0))
                return null;
            number = number * 10 + best;
        }
        return number > 0 ? number : null;
    }
}
