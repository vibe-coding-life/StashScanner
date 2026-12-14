using System.Drawing;
using StashLens.Models;
using Tesseract;
using StashLens.Recognition;

namespace StashLens.Services;

public sealed record AmmoHit(Rectangle Bounds, string Name, string PenInfo, AmmoDecision Decision, float Confidence,
    string? PriceLabel = null,ArmorRatingBadge? ArmorRating=null,string? OverlayLabel=null,bool Muted=false);
public sealed record ScanSummary(
    List<AmmoHit> Hits, int Scanned, int Uncertain,
    IReadOnlyList<Rectangle>? Tiles = null,
    int Empty = 0,
    IReadOnlyList<string>? OcrSamples = null,
    IReadOnlyList<SlotResult>? Results = null, int Keep = 0, int Sell = 0, int NonAmmo = 0);
public readonly record struct ScanProgress(int Completed,int Total);

/// <summary>Screenshot-only hybrid recognition. Unknown identities are never marked SELL.</summary>
public sealed class AmmoScanner
{
    private readonly HybridRecognizer _recognizer;
    private readonly IReadOnlySet<string> _supportedNames;
    public AmmoScanner(AmmoCatalog catalog)
    {_supportedNames=catalog.Entries.Select(e=>AmmoCatalog.Normalize(e.Code)).ToHashSet();_recognizer = new(catalog,
        Path.Combine(AppContext.BaseDirectory, "Assets", "icon-references.json"));}
    public AmmoScanner(AmmoCatalog catalog,IReadOnlyList<IconReference> references,
        IReadOnlyList<MaskedIconReference>? maskedReferences=null,IReadOnlyList<VerifiedAmmoItem>? trustedItems=null,
        InventoryFontOcr? sourceFont=null,AmmoLibrary? priceLibrary=null)
    {_supportedNames=catalog.Entries.Select(e=>AmmoCatalog.Normalize(e.Code)).ToHashSet();_recognizer = new(catalog,references.ToArray(),maskedReferences?.ToArray(),trustedItems?.ToArray(),
            CombinedFont(sourceFont),priceLibrary);}
    private static InventoryFontOcr? CombinedFont(InventoryFontOcr? source)
    {
        string path=Path.Combine(AppContext.BaseDirectory,"Assets","inventory-font.json");
        var original=File.Exists(path)?InventoryFontOcr.Load(path):null;
        return source is null?original:original is null?source:InventoryFontOcr.Merge(original,source);
    }

    public ScanSummary Scan(Bitmap image, IReadOnlyList<ScanRegion> regions, AppSettings settings, CancellationToken cancellation,IProgress<ScanProgress>? progress=null)
    {
        var tiles = new List<Rectangle>();
        foreach (var region in regions)
            for (int y = region.Y; y + settings.CellSize <= region.Y + region.Height; y += settings.CellSize)
                for (int x = region.X; x + settings.CellSize <= region.X + region.Width; x += settings.CellSize)
                    tiles.Add(new Rectangle(x, y, settings.CellSize, settings.CellSize));
        return ScanCells(image, tiles, settings, cancellation,progress);
    }

    public ScanSummary ScanCells(Bitmap image, IReadOnlyList<Rectangle> tiles, AppSettings settings, CancellationToken cancellation,IProgress<ScanProgress>? progress=null)
    {
        cancellation.ThrowIfCancellationRequested();
        progress?.Report(new(0,tiles.Count));
        settings = settings.Snapshot();
        var pixels = BitmapPixels.Read(image);
        var results = new List<SlotResult>();
        using var reader = new TesseractLabelReader(useAccurateFallback:true,fallbackBelow:(float)Math.Clamp(settings.MinimumOcrConfidence,0,1),supportedNames:_supportedNames);
        bool InFrame(Rectangle tile) => tile.Width >= 8 && tile.Height >= 8 && tile.Left >= 0 && tile.Top >= 0
            && tile.Right <= image.Width && tile.Bottom <= image.Height;
        var priced = _recognizer.RecognizePricedCells(pixels, tiles.Where(InFrame).ToArray(), settings.MinimumPenetration,
            settings.MinimumOcrConfidence, cancellation, settings.AmmoPreferences, reader);
        int completed=0;
        foreach (var tile in tiles)
        {
            cancellation.ThrowIfCancellationRequested();
            if (priced.TryGetValue(tile, out var match))
                results.Add(match);
            else if (InFrame(tile))
                results.Add(_recognizer.Recognize(pixels, tile, reader,
                    settings.MinimumPenetration, settings.MinimumOcrConfidence, cancellation, settings.AmmoPreferences));
            progress?.Report(new(++completed,tiles.Count));
        }
        var hits = results.Where(r => r.Decision == AmmoDecision.Keep || settings.ShowSellHighlights && r.Decision == AmmoDecision.Sell)
            .Select(r => new AmmoHit(r.Bounds, $"{r.DisplayCode} ({r.Calibre})", r.Penetration is null ? r.Reason : $"Pen {r.Penetration}", r.Decision, (float)r.Confidence)).ToList();
        var samples = results.Select(r => $"[{r.Bounds.X},{r.Bounds.Y}] {r.Decision}: {r.Code ?? "?"} {r.Reason}; "
            + string.Join(" | ", r.Readings.Select(o => $"{o.Pass}:{o.Text}({o.Confidence:P0})"))).ToArray();
        return new(hits, results.Count, results.Count(r => !r.Empty && r.PlausibleAmmo && r.Decision == AmmoDecision.Unknown), tiles,
            results.Count(r => r.Empty), samples, results,
            results.Count(r => r.Decision == AmmoDecision.Keep), results.Count(r => r.Decision == AmmoDecision.Sell),
            results.Count(r => !r.Empty && !r.PlausibleAmmo));
    }

}
