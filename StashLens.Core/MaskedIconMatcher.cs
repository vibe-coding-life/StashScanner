using System.Text.RegularExpressions;
using StashLens.Models;

namespace StashLens.Recognition;

/// <summary>
/// Body pixels derived from a genuinely transparent, independently item-bound
/// 64px source image. Pixels and mask describe the inner 62px game grid tile.
/// This is a separate reference format; it never promotes screenshot templates.
/// </summary>
public sealed record MaskedIconReference(string ItemId, string Code, string Calibre,
    string Source, byte[] BodyRgb, byte[] OpaqueMask, int Version = 1);

public sealed record MaskedIconMatch(string Code, string Calibre, string ItemId,
    double Score, double RunnerUpCalibreScore, double Margin,
    bool CompleteCalibreCoverage, bool Identified,double ColourScore=0,double ColourMargin=0,string? ColourItemId=null)
{
    // Kept separate from the established .95/.10 identity rule. The caller must
    // additionally require two high-confidence native title reads for this path.
    public bool NearExactBody => CompleteCalibreCoverage
        && Score>=MaskedIconMatcher.NearExactMinimumScore && Margin>=MaskedIconMatcher.NearExactMinimumMargin;
    // An additional path retains absolute RGB colour, which channel-centred
    // correlation discards. Both complete comparisons must select the same ID.
    public bool ColourCorroborated => CompleteCalibreCoverage&&Score>=.98&&Margin>=.05
        &&ColourScore>=.95&&ColourMargin>=.05&&ColourItemId==ItemId;
}

/// <summary>
/// An original opacity-masked RGB correlation matcher. The caller supplies the
/// credible observed title and the entire trusted same-title registry, because
/// visual similarity alone cannot distinguish ammunition names with shared art.
/// </summary>
public sealed class MaskedIconMatcher
{
    public const int SourceDimension = 64;
    public const int TileDimension = 62;
    public const int ReferenceVersion = 1;
    public const double MinimumScore = .95;
    public const double MinimumCalibreMargin = .10;
    public const double NearExactMinimumScore = .995;
    public const double NearExactMinimumMargin = .05;
    public const int MaximumTranslation = 3;
    private const int MinimumOpaquePixels = 64;
    private const int MaximumReferences = 4096;
    private const double MinimumVariance = 4;
    private const int BodyTop = 18, BodyBottom = 51, BodyLeft = 2, BodyRight = 60;
    private static readonly Regex ItemIdPattern = new("^[0-9a-f]{24}$", RegexOptions.CultureInvariant);
    private static readonly Regex SourceUrlPattern = new("(?:^|;\\s*)url=([^;\\s]+)", RegexOptions.CultureInvariant);
    private readonly IReadOnlyList<MaskedIconReference> _references;

    public MaskedIconMatcher(IReadOnlyList<MaskedIconReference> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        if (references.Count > MaximumReferences || references.Any(reference => !IsValid(reference)))
            throw new InvalidDataException("Invalid masked image references.");
        // Keep scan models stable if a caller subsequently edits its cache arrays.
        _references = references.Select(reference => reference with {
            BodyRgb = (byte[])reference.BodyRgb.Clone(),
            OpaqueMask = (byte[])reference.OpaqueMask.Clone()
        }).ToArray();
    }

    internal PricedAmmoMatcher CreatePricedMatcher(IEnumerable<VerifiedAmmoItem> trustedItems)
        => new(_references, trustedItems);

    /// <summary>
    /// Crop the producer's one-cell 64px image to its inner 62px tile. Alpha is
    /// read from the real decoded bytes, never inferred from an opaque icon.
    /// The downloader must bind the URL and byte hash to trusted item metadata.
    /// </summary>
    public static MaskedIconReference Create(VerifiedAmmoItem item, AlphaImage image, string source)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(image);
        if (!ValidIdentity(item.ItemId, item.Code, item.Calibre) || item.Width != 1 || item.Height != 1
            || !ValidSource(source, item.ItemId))
            throw new InvalidDataException("Masked reference requires an exact item-bound image identity.");
        if (image.Width != SourceDimension || image.Height != SourceDimension || image.Rgba is null
            || image.Rgba.Length != SourceDimension * SourceDimension * 4)
            throw new InvalidDataException("Masked reference image must be a decoded 64 by 64 RGBA grid item.");
        int transparent = 0;
        for (int i = 3; i < image.Rgba.Length; i += 4)
            if (image.Rgba[i] <= 20) transparent++;
        if (transparent < SourceDimension * SourceDimension / 5)
            throw new InvalidDataException("Opaque images cannot supply an independent foreground alpha mask.");
        var pixels = new byte[TileDimension * TileDimension * 3];
        var mask = new byte[TileDimension * TileDimension];
        for (int y = 0; y < TileDimension; y++)
            for (int x = 0; x < TileDimension; x++)
            {
                int input = ((y + 1) * SourceDimension + x + 1) * 4;
                int output = y * TileDimension + x;
                // Unpremultiplied source RGB retains the real body colour.
                for (int c = 0; c < 3; c++) pixels[output * 3 + c] = image.Rgba[input + c];
                mask[output] = image.Rgba[input + 3] >= 250 ? (byte)1 : (byte)0;
            }
        var reference = new MaskedIconReference(item.ItemId, item.Code, item.Calibre, source, pixels, mask);
        if (!IsValid(reference)) throw new InvalidDataException("Masked source has insufficient body evidence.");
        return reference;
    }

    /// <summary>Validate the complete cached descriptor, including its bound source URL.</summary>
    public static bool IsValid(MaskedIconReference? reference)
    {
        if (reference is null || reference.Version != ReferenceVersion
            || !ValidIdentity(reference.ItemId, reference.Code, reference.Calibre)
            || !ValidSource(reference.Source, reference.ItemId)
            || reference.BodyRgb is null || reference.BodyRgb.Length != TileDimension * TileDimension * 3
            || reference.OpaqueMask is null || reference.OpaqueMask.Length != TileDimension * TileDimension
            || reference.OpaqueMask.Any(value => value > 1)) return false;
        int totalOpaque = reference.OpaqueMask.Sum(value => (int)value);
        if (totalOpaque > TileDimension * TileDimension * .8) return false;
        // A blank/flat/near-transparent template cannot establish an identity.
        return Correlation(reference, new PixelImage(TileDimension, TileDimension, reference.BodyRgb), 0, 0) >= .999999;
    }

    /// <summary>
    /// Return a diagnostic best match, but set Identified only if every same-code
    /// item in the supplied trusted registry has an independent profile and the
    /// absolute body score and competing-calibre margin pass. Missing alternatives
    /// and indistinguishable sprites always abstain.
    /// </summary>
    public MaskedIconMatch? Match(PixelImage tile, string observedCode,
        IEnumerable<VerifiedAmmoItem> trustedItems, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(tile);
        ArgumentNullException.ThrowIfNull(trustedItems);
        cancellation.ThrowIfCancellationRequested();
        string code = AmmoCatalog.Normalize(observedCode ?? "");
        double aspect = tile.Width / (double)Math.Max(1, tile.Height);
        if (code.Length == 0 || tile.Width is < 24 or > 512 || tile.Height is < 24 or > 512
            || aspect is < .80 or > 1.25) return null;
        var items = trustedItems.Where(item => item is not null
            && AmmoCatalog.Normalize(item.Code) == code).ToArray();
        if (items.Length == 0 || items.Length > MaximumReferences
            || items.Any(item => !ValidIdentity(item.ItemId, item.Code, item.Calibre)
                || item.Width != 1 || item.Height != 1)) return null;
        // Conflicting metadata for the same item ID is not a complete registry.
        if (items.GroupBy(item => item.ItemId).Any(group => group.Select(item =>
            (AmmoCatalog.Normalize(item.Code), item.Calibre)).Distinct().Count() != 1)) return null;
        items = items.DistinctBy(item => item.ItemId).ToArray();
        var relevant = _references.Where(reference => AmmoCatalog.Normalize(reference.Code) == code
            && items.Any(item => item.ItemId == reference.ItemId && item.Calibre == reference.Calibre)).ToArray();
        if (relevant.Length == 0) return null;
        bool complete = items.All(item => relevant.Any(reference => reference.ItemId == item.ItemId
            && reference.Calibre == item.Calibre));
        var normalized = tile.Width == TileDimension && tile.Height == TileDimension
            ? tile : tile.Resize(TileDimension, TileDimension);
        // Detected cells often include an extra grid-border row/column (62x63,
        // 63x62 or 63x63). Resizing those distorts otherwise identical bullets.
        // Compare the native inner tile too, against EVERY calibre alternative.
        var observations=new List<PixelImage> {normalized};
        if(tile.Width is >=TileDimension and <=68&&tile.Height is >=TileDimension and <=68
            &&(tile.Width!=TileDimension||tile.Height!=TileDimension))
            {
            // A detected first row can include up to six extra pixels above/below
            // the native tile. Compare both ends on each axis for all alternatives;
            // the existing bounded translation covers the intervening positions.
            foreach(int y in new[]{0,tile.Height-TileDimension}.Distinct())
                foreach(int x in new[]{0,tile.Width-TileDimension}.Distinct())
                    observations.Add(tile.Crop(new System.Drawing.Rectangle(x,y,TileDimension,TileDimension)));
        }
        var scores = new List<(MaskedIconReference Reference, double Score,double Colour)>();
        foreach (var reference in relevant)
        {
            cancellation.ThrowIfCancellationRequested();
            double best = 0,colourBest=0;
            foreach(var observation in observations)
            for (int dy = -MaximumTranslation; dy <= MaximumTranslation; dy++)
                for (int dx = -MaximumTranslation; dx <= MaximumTranslation; dx++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    double score=Correlation(reference, observation, dx, dy,out double colour);
                    best = Math.Max(best,score);colourBest=Math.Max(colourBest,colour);
                }
            scores.Add((reference, best,colourBest));
        }
        var ranked = scores.OrderByDescending(match => match.Score)
            .ThenBy(match => match.Reference.ItemId, StringComparer.Ordinal).ToArray();
        var first = ranked[0];
        double runner = ranked.Where(match => match.Reference.Calibre != first.Reference.Calibre)
            .Select(match => match.Score).DefaultIfEmpty(0).Max();
        double margin = first.Score - runner;
        var colourFirst=scores.OrderByDescending(s=>s.Colour).ThenBy(s=>s.Reference.ItemId,StringComparer.Ordinal).First();
        double colourRunner=scores.Where(s=>s.Reference.Calibre!=colourFirst.Reference.Calibre).Select(s=>s.Colour).DefaultIfEmpty(0).Max();
        return new(first.Reference.Code, first.Reference.Calibre, first.Reference.ItemId,
            first.Score, runner, margin, complete,
            complete && first.Score >= MinimumScore && margin >= MinimumCalibreMargin,colourFirst.Colour,colourFirst.Colour-colourRunner,colourFirst.Reference.ItemId);
    }

    private static double Correlation(MaskedIconReference reference, PixelImage tile, int dx, int dy)
        =>Correlation(reference,tile,dx,dy,out _);
    private static double Correlation(MaskedIconReference reference, PixelImage tile, int dx, int dy,out double colour)
    {
        colour=0;
        // Channel means remove additive background/lighting offsets. The source
        // alpha mask selects opaque body pixels; title, count and grid background
        // do not participate. Source and observation must both have real variation.
        Span<double> sourceSum = stackalloc double[3];
        Span<double> observedSum = stackalloc double[3];
        double sourceSquares = 0, observedSquares = 0, products = 0;
        int count = 0;
        for (int y = BodyTop; y < BodyBottom; y++)
            for (int x = BodyLeft; x < BodyRight; x++)
            {
                int sx = x - dx, sy = y - dy;
                if (sx < 0 || sy < 0 || sx >= TileDimension || sy >= TileDimension) continue;
                int source = sy * TileDimension + sx;
                if (reference.OpaqueMask[source] == 0) continue;
                int observed = (y * TileDimension + x) * 3;
                count++;
                for (int c = 0; c < 3; c++)
                {
                    double a = reference.BodyRgb[source * 3 + c], b = tile.Rgb[observed + c];
                    sourceSum[c] += a; observedSum[c] += b;
                    sourceSquares += a * a; observedSquares += b * b; products += a * b;
                }
            }
        if (count < MinimumOpaquePixels) return 0;
        double colourDenominator=Math.Sqrt(sourceSquares*observedSquares);
        double squaredError=sourceSquares+observedSquares-2*products;
        for (int c = 0; c < 3; c++)
        {
            sourceSquares -= sourceSum[c] * sourceSum[c] / count;
            observedSquares -= observedSum[c] * observedSum[c] / count;
            products -= sourceSum[c] * observedSum[c] / count;
        }
        if (sourceSquares < count * MinimumVariance || observedSquares < count * MinimumVariance) return 0;
        if(colourDenominator>0)colour=Math.Clamp(1-squaredError/colourDenominator,0,1);
        return Math.Clamp(products / Math.Sqrt(sourceSquares * observedSquares), 0, 1);
    }

    private static bool ValidIdentity(string? itemId, string? code, string? calibre) =>
        itemId is not null && ItemIdPattern.IsMatch(itemId) && !string.IsNullOrWhiteSpace(code)
        && code.Length <= 64 && !string.IsNullOrWhiteSpace(calibre) && calibre.Length <= 64;

    private static bool ValidSource(string? source, string itemId)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > 4096) return false;
        string url = source.StartsWith("https://", StringComparison.Ordinal) ? source
            : SourceUrlPattern.Match(source).Groups[1].Value;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || uri.Host != "assets.tarkov.dev" || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;
        return new[] { "base-image", "icon" }.Any(kind => new[] { "webp", "png", "jpg", "jpeg" }
            .Any(extension => uri.AbsolutePath == $"/{itemId}-{kind}.{extension}"));
    }
}
