using System.Drawing;

namespace StashLens.Recognition;

internal enum TraderCurrency { Roubles, Euros, Dollars }

/// <summary>Locate the currency marker and its adjacent amount on a trader tile.</summary>
internal sealed record TraderPriceLabel(PixelImage Tile, Point BodyOffset, bool StockOffer, TraderCurrency Currency)
{
    private const int Size = MaskedIconMatcher.TileDimension;
    private readonly record struct Marker(Point Position, TraderCurrency Currency);

    // The large price icon has a longer stem and a second crossbar. The
    // adjacent amount uses the smaller inventory font.
    private static readonly string[] Rouble =
    [
        ".########..", ".#########.", ".##.....###", ".##......##", ".##......##",
        ".##.....###", "##########.", "#########..", ".##........", "#########..",
        "#########..", ".##........", ".##........", ".##........", ".##........"
    ];
    private static readonly string[] Euro =
    [
        "....#####...", "...########.", "..##.....###", "..#.......##", "..#.......##",
        "..#.........", "#########...", ".########...", ".########...", "#########...",
        "..#.........", "..#.........", "..##......#.", "..#########.", "...#######.."
    ];
    // The 18 November game's balance shows the dollar with separate strokes
    // above and below the S. Allow the connected-stem form separately.
    private static readonly string[] Dollar =
    [
        ".....#.....", "...#####...", "..#######..", "..#........", "..#........",
        "..##.......", "..###......", "....###....", "......###..", "........#..",
        "........##.", "........#..", "..#######..", "..######...", ".....#....."
    ];
    private static readonly string[] DollarWithStem =
    [
        ".....#.....", ".....#.....", "...#####...", "..##.#..#..", ".##..#.....",
        ".##..#.....", "..####.....", "...#####...", ".....####..", ".....#..#..",
        ".....#..#..", ".##..#.##..", "..######...", ".....#.....", ".....#....."
    ];
    // The ending of the trader stock quantity "A LOT". The player’s stacks
    // show a numeric count, or no count when there is just one round.
    private static readonly string[] StockCounter =
    [
        "#......####..#####", "#.....#....#....#.", "#.....#....#....#.", "#.....#....#....#.",
        "#.....#....#....#.", "#.....#....#....#.", "#.....#....#....#.", "#####..####.....#."
    ];

    public static TraderPriceLabel? Find(PixelImage tile)
    {
        if (tile.Width is < 24 or > 512 || tile.Height is < 24 or > 512
            || tile.Width / (double)tile.Height is < .80 or > 1.25) return null;

        // Detected borders can add a few pixels to a native-size slot. Keep
        // the original pixels at that size and let the icon locate the origin.
        var image = tile.Width is >= 57 and <= 68 && tile.Height is >= 57 and <= 68
            ? tile : tile.Resize(Size, Size);
        if (FindMarker(image) is not { } marker) return null;
        var offset = new Point(marker.Position.X - 3, marker.Position.Y - 3);

        bool stock = false;
        for (int y = offset.Y + 48; y <= offset.Y + 52; y++)
            for (int x = offset.X + 40; x <= offset.X + 43; x++)
                if (GlyphOverlap(image, StockCounter, x, y) >= .76) stock = true;
        return new(image, offset, stock, marker.Currency);
    }

    internal static Point? FindTileOrigin(PixelImage corner)
        => FindMarker(corner) is { } marker ? new Point(marker.Position.X - 3, marker.Position.Y - 3) : null;

    private static Marker? FindMarker(PixelImage image)
    {
        if (image.Width < 24 || image.Height < 15) return null;

        return Match(Rouble, TraderCurrency.Roubles, .82)
            ?? Match(Euro, TraderCurrency.Euros, .80)
            ?? Match(Dollar, TraderCurrency.Dollars, .78)
            ?? Match(DollarWithStem, TraderCurrency.Dollars, .78);

        Marker? Match(string[] glyph, TraderCurrency currency, double best)
        {
            Point? position = null;
            for (int y = 0; y <= Math.Min(11, image.Height - glyph.Length); y++)
                for (int x = 0; x <= Math.Min(10, image.Width - 24); x++)
                {
                    if (currency == TraderCurrency.Roubles && (!Ink(image, x + 2, y + 1) || !Ink(image, x + 2, y + 10)))
                        continue;
                    if (currency == TraderCurrency.Euros && (!Ink(image, x + 2, y + 6) || !Ink(image, x + 2, y + 9)))
                        continue;
                    if (currency == TraderCurrency.Dollars && (!Ink(image, x + 5, y) || !Ink(image, x + 5, y + glyph.Length - 1)))
                        continue;
                    double score = GlyphOverlap(image, glyph, x, y);
                    if (score < best || !HasAmount(image, x, y)) continue;
                    best = score;
                    position = new Point(x, y);
                }
            return position is Point location ? new Marker(location, currency) : null;
        }
    }

    private static bool HasAmount(PixelImage image, int x, int y)
    {
        int ink = 0;
        for (int row = y; row < y + 9; row++)
            for (int col = x + 13; col < x + 24; col++)
                if (Ink(image, col, row) && ++ink >= 9) return true;
        return false;
    }

    private static double GlyphOverlap(PixelImage image, string[] glyph, int x, int y)
    {
        if (x < 0 || y < 0 || x + glyph[0].Length > image.Width || y + glyph.Length > image.Height)
            return 0;
        int common = 0, union = 0;
        for (int row = 0; row < glyph.Length; row++)
            for (int col = 0; col < glyph[row].Length; col++)
            {
                bool expected = glyph[row][col] == '#';
                bool observed = Ink(image, x + col, y + row);
                if (expected && observed) common++;
                if (expected || observed) union++;
            }
        return common / (double)union;
    }

    private static bool Ink(PixelImage image, int x, int y)
    {
        int index = (y * image.Width + x) * 3;
        int r = image.Rgb[index], g = image.Rgb[index + 1], b = image.Rgb[index + 2];
        int low = Math.Min(r, Math.Min(g, b));
        return low >= 137 && Math.Max(r, Math.Max(g, b)) - low <= 50;
    }
}
