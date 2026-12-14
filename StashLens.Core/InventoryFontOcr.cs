using System.Text.Json;

namespace StashLens.Recognition;

public sealed record FontTrainingTile(PixelImage Pixels, string Title, string Source);
public sealed record FontGlyph(string Character, int Width, int Height, byte[] Ink, string Source);
public sealed record FontReading(string Title, double Score, double Margin,
    double WholeWordScore, double WeakestCharacterScore);

/// <summary>
/// Matches inventory titles by composing character samples learned from explicitly
/// designated screenshot training tiles. Scores are shape similarities, not OCR
/// probabilities, and provide no item, calibre or penetration verification.
/// </summary>
public sealed class InventoryFontOcr
{
    private const int ModelVersion = 1;
    private const int GlyphHeight = 8;
    private readonly Dictionary<char, FontGlyph[]> glyphs;
    public IReadOnlyList<FontGlyph> Samples { get; }

    private InventoryFontOcr(IEnumerable<FontGlyph> samples)
    {
        var snapshot = samples.ToArray();
        if (snapshot.Length is 0 or > 1024 || snapshot.Any(g => g is null || g.Character is null || g.Character.Length != 1
            || char.IsWhiteSpace(g.Character[0]) || g.Width is < 1 or > 16
            || g.Height != GlyphHeight || g.Ink is null || g.Ink.Length != g.Width * g.Height
            || g.Ink.Any(p => p is not (0 or 1)) || string.IsNullOrWhiteSpace(g.Source)))
            throw new InvalidDataException("Invalid inventory-font character samples.");
        Samples = Array.AsReadOnly(snapshot.Select(g => g with { Ink = g.Ink.ToArray() }).ToArray());
        glyphs = Samples.GroupBy(g => g.Character[0]).ToDictionary(g => g.Key, g => g.ToArray());
    }

    public static InventoryFontOcr Train(IEnumerable<FontTrainingTile> training)
    {
        var result = new List<FontGlyph>();
        foreach (var tile in training)
        {
            if (string.IsNullOrWhiteSpace(tile.Title) || string.IsNullOrWhiteSpace(tile.Source))
                throw new ArgumentException("Training tiles require a title and provenance.");
            var characters = tile.Title.Where(c => !char.IsWhiteSpace(c)).ToArray();
            foreach (int threshold in new[] { 80, 95, 110 })
            {
                var word = Extract(tile.Pixels, threshold);
                if (word is null) continue;
                var runs = Runs(word);
                // Touching letters cannot be assigned safely using a known word.
                // Another independently separated sample must supply that letter.
                if (runs.Count != characters.Length) continue;
                for (int i = 0; i < characters.Length; i++)
                {
                    var (left, right) = runs[i];
                    int width = right - left;
                    if (width > 16) continue;
                    var ink = new byte[width * GlyphHeight];
                    for (int y = 0; y < GlyphHeight; y++)
                        for (int x = 0; x < width; x++)
                            ink[y * width + x] = word.Ink[y * word.Width + left + x];
                    string character = characters[i].ToString();
                    if (!result.Any(g => g.Character == character && g.Width == width && g.Ink.SequenceEqual(ink)))
                        result.Add(new(character, width, GlyphHeight, ink, tile.Source));
                }
            }
        }
        return new(result);
    }

    public static InventoryFontOcr Load(string path)
    {
        if (new FileInfo(path).Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Inventory-font model exceeds the supported size.");
        var document = JsonSerializer.Deserialize<FontDocument>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("Missing inventory-font model.");
        if (document.Version != ModelVersion || document.Glyphs is null)
            throw new InvalidDataException("Unsupported inventory-font model version.");
        return new(document.Glyphs);
    }

    public static InventoryFontOcr Merge(InventoryFontOcr first,InventoryFontOcr second)
        =>new(first.Samples.Concat(second.Samples).DistinctBy(s=>s.Character+":"+s.Width+":"+Convert.ToBase64String(s.Ink)));

    public void Save(string path) => File.WriteAllText(path,
        JsonSerializer.Serialize(new FontDocument(ModelVersion, Samples), JsonOptions) + "\n");

    public bool Supports(string title) => title.Length > 0 && title.All(c => c == ' ' || glyphs.ContainsKey(c));

    public IReadOnlyList<FontReading> Read(PixelImage tile, IEnumerable<string> dictionary, int maximumResults = 3)
    {
        if (maximumResults is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(maximumResults));
        var words = new[] { 80, 95, 110 }.Select(c => Extract(tile, c)).Where(w => w is not null).Cast<Word>().ToArray();
        if (words.Length == 0) return [];
        var ranked = dictionary.Where(t => !string.IsNullOrWhiteSpace(t) && t.Length <= 32)
            .Distinct(StringComparer.Ordinal).Where(Supports)
            .Select(title =>
            {
                var best = words.Select(w => Match(w, title)).OrderByDescending(m => m.Score).First();
                return new FontReading(title, best.Score, 0, best.WholeWord, best.Weakest);
            })
            .Where(r => r.Score > 0)
            .OrderByDescending(r => r.Score).ThenBy(r => r.Title, StringComparer.Ordinal).ToArray();
        return ranked.Take(maximumResults).Select((r, i) => r with
        {
            Margin = Math.Max(0, r.Score - (i + 1 < ranked.Length ? ranked[i + 1].Score : 0))
        }).ToArray();
    }

    private MatchResult Match(Word word, string title)
    {
        var states = new Dictionary<int, State> { [0] = new(0, 0, 1) };
        foreach (char character in title)
        {
            var next = new Dictionary<int, State>();
            bool space = character == ' ';
            var variants = space
                ? Enumerable.Range(3, 5).Select(w => new FontGlyph(" ", w, GlyphHeight, new byte[w * GlyphHeight], "spacing")).ToArray()
                : glyphs[character];
            foreach (var (start, state) in states)
                foreach (int gap in space ? new[] { 0 } : new[] { 0, 1, 2 })
                    foreach (var variant in variants)
                    {
                        int left = start + gap, end = left + variant.Width;
                        if (end > word.Width) continue;
                        int errors = 0, foreground = 0, gapInk = 0;
                        for (int y = 0; y < GlyphHeight; y++)
                        {
                            for (int x = start; x < left; x++) gapInk += word.Ink[y * word.Width + x];
                            for (int x = 0; x < variant.Width; x++)
                            {
                                int observed = word.Ink[y * word.Width + left + x], expected = variant.Ink[y * variant.Width + x];
                                errors += observed ^ expected;
                                foreground += observed + expected;
                            }
                        }
                        double characterScore = space ? 1 : Math.Clamp(1 - errors / (double)Math.Max(1, foreground), 0, 1);
                        var candidate = new State(state.Errors + errors + gapInk * 2,
                            state.Foreground + foreground + gapInk, Math.Min(state.Weakest, characterScore));
                        if (!next.TryGetValue(end, out var existing) || candidate.Quality > existing.Quality)
                            next[end] = candidate;
                    }
            states = next;
            if (states.Count == 0) return default;
        }
        if (!states.TryGetValue(word.Width, out var final) || final.Foreground < 8) return default;
        double whole = Math.Clamp(1 - final.Errors / (double)final.Foreground, 0, 1);
        // An incorrect single digit must not disappear inside a long word average.
        // Both components remain uncalibrated, bounded shape similarities.
        return new((whole + final.Weakest) / 2, whole, final.Weakest);
    }

    private static Word? Extract(PixelImage original, int threshold)
    {
        if (original.Width < 12 || original.Height < 12 || original.Width > original.Height * 3) return null;
        var tile = original.Height == 62 ? original : original.Resize(
            Math.Max(1, (int)Math.Round(original.Width * 62d / original.Height)), 62);
        int height = Math.Min(tile.Height, Math.Max(12, (int)Math.Round(tile.Height * .26)));
        var mask = new byte[tile.Width * height];
        for (int y = 1; y < height; y++)
            for (int x = 1; x < tile.Width; x++)
            {
                int p = (y * tile.Width + x) * 3;
                int spread = Math.Max(tile.Rgb[p], Math.Max(tile.Rgb[p + 1], tile.Rgb[p + 2]))
                    - Math.Min(tile.Rgb[p], Math.Min(tile.Rgb[p + 1], tile.Rgb[p + 2]));
                if (spread <= 45 && tile.Luma(x, y) > threshold) mask[y * tile.Width + x] = 1;
            }
        int bestStart = -1, bestEnd = -1, bestCount = 0, bandStart = -1, count = 0;
        for (int y = 0; y <= height; y++)
        {
            int rowCount = y < height ? Enumerable.Range(0, tile.Width).Sum(x => mask[y * tile.Width + x]) : 0;
            // Two narrow P stems have just two lit pixels in their bottom
            // rows. Requiring three truncates PP into its top bowls.
            bool occupied = rowCount >= 2 && rowCount < tile.Width * .85;
            if (occupied) { if (bandStart < 0) bandStart = y; count += rowCount; }
            else if (bandStart >= 0)
            {
                if (y - bandStart >= 3 && count > bestCount) { bestStart = bandStart; bestEnd = y; bestCount = count; }
                bandStart = -1; count = 0;
            }
        }
        if (bestStart < 0 || bestEnd - bestStart > 12) return null;
        int left = tile.Width, right = -1;
        for (int y = bestStart; y < bestEnd; y++)
            for (int x = 1; x < tile.Width; x++)
                if (mask[y * tile.Width + x] != 0) { left = Math.Min(left, x); right = Math.Max(right, x); }
        if (right < left) return null;
        int width = right - left + 1, bandHeight = bestEnd - bestStart;
        var output = new byte[width * GlyphHeight];
        for (int y = 0; y < GlyphHeight; y++)
            for (int x = 0; x < width; x++)
            {
                int sourceY = Math.Min(bandHeight - 1, (int)Math.Floor((y + .5) * bandHeight / GlyphHeight));
                output[y * width + x] = mask[(bestStart + sourceY) * tile.Width + left + x];
            }
        return new(width, output);
    }

    private static List<(int Left, int Right)> Runs(Word word)
    {
        var runs = new List<(int, int)>();
        int start = -1;
        for (int x = 0; x <= word.Width; x++)
        {
            bool occupied = x < word.Width && Enumerable.Range(0, GlyphHeight).Any(y => word.Ink[y * word.Width + x] != 0);
            if (occupied && start < 0) start = x;
            else if (!occupied && start >= 0) { runs.Add((start, x)); start = -1; }
        }
        return runs;
    }

    private sealed record FontDocument(int Version, IReadOnlyList<FontGlyph> Glyphs);
    private sealed record Word(int Width, byte[] Ink);
    private readonly record struct MatchResult(double Score, double WholeWord, double Weakest);
    private readonly record struct State(int Errors, int Foreground, double Weakest)
    {
        public double Quality => Foreground == 0 ? 0 : (1 - Errors / (double)Foreground + Weakest) / 2;
    }
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
}
