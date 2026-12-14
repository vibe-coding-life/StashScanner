using System.Drawing;
using StashLens.Recognition;

namespace StashLens.Services;

internal sealed record ItemVisionAttempt(string Stage,string Outcome,Rectangle Bounds,string? CandidateId=null,double? Score=null,string? RawText=null,IReadOnlyList<MarketWord>? Readings=null,double? Margin=null,IReadOnlyList<ImageCandidate>? Alternatives=null,string? CropPngBase64=null,string? CropSha256=null);
internal sealed record ItemVisionResult(ItemMatch Match,string Method,string RawTitle,double Confidence,float Scale,string? ImageCandidateId=null,double? ImageConfidence=null,IReadOnlyList<ItemVisionAttempt>? Attempts=null)
{
    internal bool HasTarget=>Match.Item is not null||Attempts?.Any(a=>a.Readings is {Count:>0}||a.Stage is "located item title" or "item title" or "grid title" or "image match" or "inspection native title")==true;
}

internal sealed partial class ItemVisionReader : IDisposable
{
    private readonly ItemTextSession _textSession = new();
    private readonly ItemNameIndex _itemNames;
    private readonly IReadOnlyList<ItemQuote> _items;
    private sealed record IconState(ItemImageIndex Index, FullSourceItemMatcher Matcher);
    private IconState? _icons;

    internal int TextCacheHits => _textSession.CacheHits;
    internal int TextEnginesLoaded => _textSession.EnginesLoaded;
    internal bool IconsReady => _icons is not null;
    internal int LoadedTemplates => _icons?.Index.Files.Count ?? 0;
    internal int ReferenceFiles => _icons?.Index.ReferenceFiles ?? 0;

    internal ItemVisionReader(IReadOnlyList<ItemQuote> items)
    {
        _items = items;
        _itemNames = _textSession.Index(items);
    }

    internal void InitializeIcons(string directory, bool cache, CancellationToken token)
    {
        var index = ItemImageIndex.Load(directory, _items, cache, token);
        var replacement = new IconState(index, new FullSourceItemMatcher(index.Files, _items));
        Interlocked.Exchange(ref _icons, replacement)?.Matcher.Dispose();
    }

    public void Dispose()
    {
        _textSession.Dispose();
        Interlocked.Exchange(ref _icons, null)?.Matcher.Dispose();
    }

    internal ItemVisionResult Read(Bitmap image,Size monitor,Point cursor,bool names,bool icons,bool inspectionOnly,bool rotatedIcons,CancellationToken token,bool allowInspectionFallback=true,bool tooltipOnly=false,bool diagnosticPixels=false,IProgress<string>? progress=null,bool allowVisibleTooltipFallback=false)
    {
        token.ThrowIfCancellationRequested();float scale=ItemGridGeometry.ScreenScale(monitor);
        var attempts=new List<ItemVisionAttempt>();
        ItemVisionResult Finish(ItemVisionResult result)=>result with {Attempts=attempts.ToArray(),RawTitle=result.RawTitle.Length>0?result.RawTitle:string.Join(" | ",attempts.Where(a=>!string.IsNullOrWhiteSpace(a.RawText)).Select(a=>a.RawText))};
        var iconState=_icons;
        attempts.Add(new("setup",$"Names: {names}; images: {icons}; inspection only: {inspectionOnly}; image index initialized: {IconsReady}; reference files: {ReferenceFiles}; loaded templates: {LoadedTemplates}",Rectangle.Empty));
        IReadOnlyList<TooltipNativeRead> tooltipReads=[];
        bool TooltipConflict(ItemQuote item)
        {
            var contextual=tooltipReads.Where(r=>
            {
                string text=ItemRecognition.Normalize(r.Line.Text);
                // A quantity or neighbouring grid label in a false black rectangle
                // is not a full-tooltip contradiction. Keep plausible whole titles
                // and confident canonical/variant identifiers as evidence.
                return TooltipNameRecovery.HasReadableTooltip([r])||r.Line.Confidence>=.85&&_itemNames.IsFullNameOrNumberedLabel(text);
            }).ToArray();
            return TooltipNameRecovery.HasWordExtensionConflict(item,contextual)||FullTooltipRecognition.HasConflict(item,contextual,_items);
        }
        if(names&&!inspectionOnly)
        {
            var tooltip=MarketScanner.ReadNearItemTooltip(image,cursor,scale,_items,token,_textSession,progress);
            tooltipReads=TooltipNameRecovery.Bundle(tooltip.Words);
            attempts.Add(new("item tooltip",tooltip.Match.Reason,tooltip.Match.Bounds,tooltip.Match.Item?.Id,RawText:string.Join(" | ",tooltip.Words.Select(w=>w.Text)),Readings:tooltip.Words));
            if(diagnosticPixels&&tooltip.Match.Item is null)
            {
                // Keep cursor context even when the detector picked the wrong panel.
                // Two bounded crops still reuse the already captured pixels.
                var regions=new[]{new Rectangle(cursor.X-400,cursor.Y-170,800,280)}
                    .Concat(tooltip.Words.Where(w=>w.Scope=="item-tooltip").Select(w=>w.Bounds).Distinct().Take(1));
                foreach(var proposed in regions)
                {
                    var region=Rectangle.Intersect(proposed,new Rectangle(0,0,image.Width,image.Height));if(region.IsEmpty)continue;
                    using var pixels=image.Clone(region,System.Drawing.Imaging.PixelFormat.Format24bppRgb);using var png=new MemoryStream();pixels.Save(png,System.Drawing.Imaging.ImageFormat.Png);
                    if(png.Length>256*1024)continue;byte[] bytes=png.ToArray();
                    attempts.Add(new("tooltip pixels","Exact original OCR crop for local replay; no additional screenshot",region,CropPngBase64:Convert.ToBase64String(bytes),CropSha256:Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))));
                }
            }
            if(tooltip.Match.Item is not null)return Finish(new(tooltip.Match,"Item tooltip","",tooltip.Words.Max(w=>w.Confidence),scale));
            if(tooltipOnly&&(!allowVisibleTooltipFallback||!TooltipNameRecovery.HasReadableTooltip(tooltipReads)))return Finish(new(tooltip.Match,"Item tooltip","",tooltip.Words.Select(w=>w.Confidence).DefaultIfEmpty(0).Max(),scale));
            if(tooltipOnly)attempts.Add(new("visible tooltip fallback","Full tooltip is readable but unconfirmed; checking its caption/image in the same captured frame",Rectangle.Empty));
        }
        if (!inspectionOnly && (names || icons && iconState is not null))
        {
            int extent = (int)Math.Round(896 * scale);
            var frame = new Rectangle(0, 0, image.Width, image.Height);
            var aroundCursor = new Rectangle(cursor.X - extent / 2, cursor.Y - extent / 2, extent, extent);
            var area = Rectangle.Intersect(frame, aroundCursor);
            if (!area.IsEmpty)
            {
                using var crop = area == frame ? null : image.Clone(area, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                var location = new Point(cursor.X - area.Left, cursor.Y - area.Top);
                var cell = ItemGridGeometry.CellAt(BitmapPixels.Read(crop ?? image), location, scale, token);
                if (cell.IsEmpty)
                {
                    attempts.Add(new("inventory grid", "No closed inventory tile contains the cursor", area));
                }
                else
                {
                    cell.Offset(area.Location);
                    var result = ReadCell(cell);
                    if (result is not null) return Finish(result);
                }
            }
        }

        if (names && allowInspectionFallback)
        {
            var titles = InspectHeaderGeometry.Titles(BitmapPixels.Read(image), scale, token);
            attempts.Add(new("inspection detection", $"Found {titles.Count} Inspect headers", Rectangle.Empty));
            if (titles.Count > 0) progress?.Report("Reading Inspect title…");
            var matches = new Dictionary<string, ItemVisionResult>(StringComparer.Ordinal);
            foreach (var title in titles)
            {
                var exact = MarketScanner.ReadItemTextRegions(image, [title], _items, true, token, _textSession);
                string raw = string.Join(" | ", exact.Words.Select(word => word.Text));
                attempts.Add(new("inspection native title", exact.Match.Reason, title, exact.Match.Item?.Id,
                    RawText: raw, Readings: exact.Words));
                if (exact.Match.Item is { } item && !TooltipConflict(item))
                    matches.TryAdd(item.Id, new(exact.Match, "Inspection name", raw,
                        exact.Words.Select(word => word.Confidence).DefaultIfEmpty(0).Max(), scale));
            }
            if (matches.Count == 1) return Finish(matches.Values.Single());
            if (matches.Count > 1)
                return Finish(new(new(null, "Several inspection windows are visible; close the others or click the item icon.", Rectangle.Empty),
                    "Inspection title", "", 0, scale));
        }

        string reason=attempts.Any(a=>a.Readings?.Count>0||!string.IsNullOrEmpty(a.RawText))
            ?"The item title was found but could not be confirmed. Save scan details so this can be checked."
            :"No item cell or Inspect title was found in the captured screen. Save scan details so this can be checked.";
        if(icons&&!IconsReady&&!names)reason="Item images are still preparing. Choose Names + icons or wait for image setup.";
        return Finish(new(new(null,reason,Rectangle.Empty),"Item recognition","",0,scale));

        ItemVisionResult? ReadCell(Rectangle cell)
        {
            // A word in an unrelated inventory tile can look like part of a
            // tooltip. Only whole tooltip readings can corroborate the image.
            var nativeReadings = tooltipReads.Where(read => TooltipNameRecovery.HasReadableTooltip([read])
                || _itemNames.IsFullNameOrNumberedLabel(ItemRecognition.Normalize(read.Line.Text)))
                .Select(read => read.Line).ToList();
            if (names)
            {
                progress?.Report("Reading item caption…");
                var caption = MarketScanner.ReadLocatedItemTitle(image, cell, scale, _items, token, _textSession);
                nativeReadings.AddRange(caption.Words);
                string raw = string.Join(" | ", caption.Words.Select(word => word.Text));
                attempts.Add(new("located item title", caption.Match.Reason, cell, caption.Match.Item?.Id,
                    RawText: raw, Readings: caption.Words));
                if (caption.Match.Item is { } captionItem && !TooltipConflict(captionItem))
                    return new(caption.Match with { Bounds = cell }, "Item grid + title", raw,
                        caption.Words.Max(word => word.Confidence), scale);
                if (caption.Match.Item is not null)
                    attempts.Add(new("tooltip conflict", "Native tooltip conflicts with the located caption", cell, caption.Match.Item.Id));
            }

            if (!icons || iconState is null) return null;
            var visual = iconState.Matcher.Match(image, cell, cursor, scale, rotatedIcons, token, exactFootprint: true);
            if (visual is null)
            {
                attempts.Add(new("image match", "No comparable image fits the selected tile", cell));
                return null;
            }
            var item = _items.First(quote => quote.Id == visual.Id);
            double score = visual.Score;
            double margin = visual.Candidates.Count > 1 ? score - visual.Candidates[1].Score : 0;
            bool duplicate = iconState.Index.Duplicates.Contains(item.Id);
            var located = visual.Bounds;
            attempts.Add(new("image match", duplicate ? "Image shared by several identities" : "Image candidate available",
                located, item.Id, score, Margin: margin, Alternatives: visual.Candidates));

            if (names && !duplicate)
            {
                var corroborated = ItemRecognition.MatchImageEvidence(nativeReadings, _items, item, score, margin);
                attempts.Add(new("image + native name", corroborated.Reason, located, item.Id, score, Margin: margin));
                if (corroborated.Item is not null && !TooltipConflict(item))
                    return new(corroborated with { Bounds = located }, "Item image + native name", "", score, scale, item.Id, score);

                if (visual.CompleteNameAlternatives)
                {
                    string key = ItemRecognition.Normalize(item.ShortName);
                    var exact = nativeReadings.Where(word => word.Confidence >= .85 && ItemRecognition.Normalize(word.Text) == key
                        && !string.IsNullOrWhiteSpace(word.InputIdentity)).ToArray();
                    bool pair = exact.Any(a => exact.Any(b => a.InputIdentity != b.InputIdentity && a.Bounds.IntersectsWith(b.Bounds)));
                    double nameLead = visual.NameCandidates[0].Score - visual.NameCandidates[1].Score;
                    var scoped = pair ? ItemRecognition.MatchImageEvidence(nativeReadings, _items, item, score, nameLead)
                        : new ItemMatch(null, "Two exact native labels required", Rectangle.Empty);
                    attempts.Add(new("image + shared native label", scoped.Reason, located, item.Id, score,
                        Margin: nameLead, Alternatives: visual.NameCandidates));
                    if (scoped.Item is not null && !TooltipConflict(item))
                        return new(scoped with { Bounds = located }, "Item image + native name", "", score, scale, item.Id, score);
                }
            }

            bool conflict = TooltipConflict(item) || nativeReadings.Where(word => word.Confidence >= .85).Any(word =>
            {
                string text = ItemRecognition.Normalize(word.Text);
                string expected = ItemRecognition.Normalize(item.ShortName);
                return text.StartsWith(expected, StringComparison.Ordinal) && text.Length > expected.Length
                    || text != expected && text != ItemRecognition.Normalize(item.Name)
                    && _items.Any(other => other.Id != item.Id && (text == ItemRecognition.Normalize(other.Name)
                        || text == ItemRecognition.Normalize(other.ShortName)));
            });
            if (conflict)
                attempts.Add(new("image veto", "Confident native text conflicts with the image identity", located, item.Id, score));
            if (!conflict && !duplicate && score >= .97 && margin >= .04)
                return new(new(item, "Distinct full-resolution item image", located), "Item image", "", score, scale, item.Id, score);
            return null;
        }
    }
}
