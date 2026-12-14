using System.Drawing;
using System.Security.Cryptography;
using System.Text.Json;
using StashLens.Models;

namespace StashLens.Recognition;

public sealed record OcrReading(string Text, float Confidence, string Pass,string? InputIdentity=null,string? ReaderModel=null,string? PriorText=null,float? PriorConfidence=null,string? RawText=null,IReadOnlyList<OcrReading>? Parts=null);
public interface ILabelReader : IDisposable
{
    OcrReading Read(PixelImage label, string pass, CancellationToken cancellation);
}
public sealed record IconReference(string Code, string Calibre, float[] Features,
    string Source, bool CalibreVerified = false, float[]? LabelFeatures = null,
    string Presentation = "loose-round", string? ItemId = null, string[]? CalibreAlternativeIds = null);
public sealed record Candidate(string Code, string Calibre, double TextScore, double IconScore,
    double Score, bool CalibreVerified);
public sealed record SlotResult(Rectangle Bounds, AmmoDecision Decision, string? Code,
    string? Calibre, int? Penetration, double Confidence, bool Empty, string Reason,
    IReadOnlyList<OcrReading> Readings, IReadOnlyList<Candidate> Candidates, bool PlausibleAmmo = true,
    MaskedIconMatch? BodyEvidence = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DisplayCode => Code ?? (Decision == AmmoDecision.Keep && Calibre is not null
        ? string.Join(" / ", Candidates.Select(candidate => candidate.Code)) : null);
}

/// <summary>
/// Local evidence fusion for named inventory rounds and trader-priced tiles.
/// Normal inventory titles require text/icon agreement and short or reused
/// names require explicitly verified calibre reference evidence.
/// </summary>
public sealed class HybridRecognizer
{
    private readonly AmmoCatalog _catalog;
    private readonly IReadOnlyList<IconReference> _references;
    private readonly MaskedIconMatcher? _maskedMatcher;
    private readonly PricedAmmoMatcher? _pricedMatcher;
    private readonly TraderSellPriceTable? _traderPrices;
    private readonly TraderPriceDigits? _priceDigits;
    private readonly IReadOnlyList<VerifiedAmmoItem> _trustedItems;
    private readonly InventoryFontOcr? _font;
    public HybridRecognizer(AmmoCatalog catalog, string referencesFile)
        : this(catalog, File.Exists(referencesFile)
            ? JsonSerializer.Deserialize<List<IconReference>>(File.ReadAllText(referencesFile), JsonOptions)!
            : []) { }
    public HybridRecognizer(AmmoCatalog catalog, IReadOnlyList<IconReference> references,
        IReadOnlyList<MaskedIconReference>? maskedReferences = null,
        IReadOnlyList<VerifiedAmmoItem>? trustedItems = null, InventoryFontOcr? font = null,
        AmmoLibrary? priceLibrary = null)
    {
        _catalog = catalog;
        if (references is null || references.Any(r => r.Features.Length != FeatureLength
            || r.Features.Any(f => !float.IsFinite(f))
            || r.Presentation is not ("loose-round" or "sealed-pack")
            || r.LabelFeatures is not null && (r.LabelFeatures.Length != 96 * 24 || r.LabelFeatures.Any(f => !float.IsFinite(f)))))
            throw new InvalidDataException("Invalid icon references");
        _trustedItems = trustedItems?.ToArray() ?? [];
        _references = references.Where(reference =>
        {
            var item=_trustedItems.FirstOrDefault(i=>i.ItemId==reference.ItemId);
            return item is null || reference.Calibre==item.Calibre
                && AmmoCatalog.Normalize(reference.Code)==AmmoCatalog.Normalize(item.Code)
                && reference.Presentation==(item.IsPack?"sealed-pack":"loose-round");
        }).ToArray();
        if (maskedReferences is { Count: > 0 })
        {
            _maskedMatcher = new(maskedReferences);
            if (_trustedItems.Count > 0) _pricedMatcher = _maskedMatcher.CreatePricedMatcher(_trustedItems);
        }
        if (priceLibrary is not null && font is not null && _pricedMatcher is not null)
        {
            _traderPrices = new(priceLibrary, _trustedItems);
            if (_traderPrices.Rates.Count > 0) _priceDigits = new(font);
        }
        _font = font;
    }
    public static JsonSerializerOptions JsonOptions { get; } = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    public const int FeatureLength = 32 * 24 * 3;

    public SlotResult Recognize(PixelImage image, Rectangle bounds, ILabelReader reader,
        int threshold, double minimumOcrConfidence, CancellationToken cancellation,
        IEnumerable<AmmoPreference>? preferences = null)
        => ApplyRecommendation(RecognizeCandidate(image, bounds, reader, threshold, minimumOcrConfidence, cancellation, preferences),
            threshold, minimumOcrConfidence, preferences);

    public IReadOnlyDictionary<Rectangle, SlotResult> RecognizePricedCells(PixelImage image, IReadOnlyList<Rectangle> cells,
        int threshold, double minimumOcrConfidence, CancellationToken cancellation, IEnumerable<AmmoPreference>? preferences = null,
        ILabelReader? priceRetry = null)
    {
        if (_pricedMatcher is null || _priceDigits is null || _traderPrices is null)
            return new Dictionary<Rectangle, SlotResult>();
        var results = _pricedMatcher.RecognizeCells(image, cells, _priceDigits, _traderPrices, _catalog.Entries,
            threshold, cancellation, preferences, priceRetry);
        return results.ToDictionary(pair => pair.Key,
            pair => ApplyRecommendation(pair.Value, threshold, minimumOcrConfidence, preferences));
    }

    private SlotResult ApplyRecommendation(SlotResult result, int threshold, double minimumOcrConfidence,
        IEnumerable<AmmoPreference>? preferences)
        => AmmoRecommendationGuard.Apply(NonBallisticItems.Apply(result, _catalog.Entries, minimumOcrConfidence),
            _catalog.Entries, threshold, preferences, minimumOcrConfidence);

    private SlotResult RecognizeCandidate(PixelImage image, Rectangle bounds, ILabelReader reader,
        int threshold, double minimumOcrConfidence, CancellationToken cancellation,
        IEnumerable<AmmoPreference>? preferences)
    {
        cancellation.ThrowIfCancellationRequested();
        var tile = image.Crop(bounds);
        if (TraderPriceLabel.Find(tile) is { } price)
            return _pricedMatcher?.Recognize(price, bounds, _catalog.Entries, threshold, cancellation)
                ?? PricedAmmoMatcher.Unknown(bounds, "Trader price: verified image library unavailable");
        // A two-cell sealed pack must not borrow a stretched loose-round icon.
        // Square packs cannot be separated by geometry alone: their independent
        // pack descriptors/contents are still needed before enabling recognition.
        string presentation = bounds.Width > bounds.Height * 1.4 ? "sealed-pack" : "loose-round";
        var readings = new List<OcrReading>();
        var nativeInputs=new HashSet<string>(StringComparer.Ordinal);
        string NativeInputIdentity(PixelImage label,string pass)
            =>LabelOcrPasses.PageSegmentation(pass)+":"+Convert.ToHexString(SHA256.HashData(label.Pgm()));
        bool NovelNativeInput(PixelImage label,string pass)
            => nativeInputs.Add(NativeInputIdentity(label,pass));
        OcrReading ReadNative(PixelImage label,string pass)
            =>reader.Read(label,pass,cancellation) with {InputIdentity=NativeInputIdentity(label,pass)};
        foreach (int cutoff in new[] { 80, 95, 110 })
        {
            cancellation.ThrowIfCancellationRequested();
            var label = PixelImage.PrepareLabel(tile, cutoff);
            if (label.Width > 1)
            {
                NovelNativeInput(label,$"mask-{cutoff}");
                readings.Add(ReadNative(label,$"mask-{cutoff}"));
            }
        }
        var fontReading=_font?.Read(tile,_catalog.Entries.Select(e=>e.Code).Concat(["HydraSho"])).FirstOrDefault();
        if(fontReading is {Score:>=.93,Margin:>=.06})
            readings.Add(new(fontReading.Title,(float)fontReading.Score,"font-dictionary"));
        var features = IconFeatures(tile);
        // Dictionary-constrained glyph OCR complements the general Tesseract
        // model for Tarkov's tiny UI font. It is separate from the bullet crop.
        // Same-image references alone cannot authorize SELL. Specific canonical
        // names additionally need independently corroborated item identities.
        var glyph = GlyphFeatures(tile);
        var labels = _references.Where(r => r.LabelFeatures is not null && r.Presentation == presentation)
            .GroupBy(r => AmmoCatalog.Normalize(r.Code))
            .Select(g => new { Code = g.Key, Score = g.Max(r => GlyphSimilarity(glyph, r.LabelFeatures!)) })
            .OrderByDescending(g => g.Score).ToArray();
        bool fontRejectsIncompleteDictionary=fontReading is {Score:>=.98,Margin:>=.10}
            && labels.Length>0 && (labels[0].Score<.98 || !_references.Any(r=>r.LabelFeatures is not null
                && AmmoCatalog.Normalize(r.Code)==AmmoCatalog.Normalize(fontReading.Title)))
            && AmmoCatalog.Normalize(fontReading.Title)!=labels[0].Code;
        if (!fontRejectsIncompleteDictionary && labels.Length > 0 && labels[0].Score >= .93
            && (labels.Length == 1 || labels[0].Score - labels[1].Score >= .04))
            readings.Add(new(labels[0].Code, (float)labels[0].Score, "glyph-dictionary"));
        bool empty = readings.All(r => string.IsNullOrEmpty(AmmoCatalog.Normalize(r.Text)))
            && features.Select(Math.Abs).Average() < .025;
        double glyphMargin = labels.Length == 0 ? 0 : labels.Length == 1 ? 1 : labels[0].Score - labels[1].Score;
        var nominal = Fuse(bounds, readings, features, threshold, minimumOcrConfidence, empty, presentation,
            preferences, glyphMargin);
        if(nominal.Decision==AmmoDecision.Unknown&&!empty&&nominal.PlausibleAmmo)
        {
            foreach(var pass in new[]{(4,8,"tight-4-line"),(6,8,"tight-6-line"),(6,8,"tight-6-block"),(4,10,"tight-tall-4-line"),(6,10,"tight-tall-6-line")})
            {
                var label=PixelImage.PrepareTightLabel(tile,pass.Item1,nativeHeight:pass.Item2);
                if(label.Width>1&&NovelNativeInput(label,pass.Item3))readings.Add(ReadNative(label,pass.Item3));
            }
            nominal=Fuse(bounds,readings,features,threshold,minimumOcrConfidence,empty,presentation,preferences,glyphMargin);
        }
        // Small antialiased titles can have only one confident native reading
        // at the initial masks. Retry only an already corroborated specific
        // sale hypothesis with strong independent word/body evidence. Existing
        // fusion, contradiction and native-only aligned-sale gates still apply.
        if(NeedsExactTitleRetry(nominal,readings,threshold,minimumOcrConfidence,presentation,
            preferences,glyphMargin))
        {
            foreach(int cutoff in new[]{125,140})
            {
                cancellation.ThrowIfCancellationRequested();
                var label=PixelImage.PrepareLabel(tile,cutoff);
                if(label.Width>1)
                {
                    NovelNativeInput(label,$"mask-{cutoff}-retry");
                    readings.Add(ReadNative(label,$"mask-{cutoff}-retry"));
                }
            }
            nominal=Fuse(bounds,readings,features,threshold,minimumOcrConfidence,empty,presentation,
                preferences,glyphMargin);
        }
        if(nominal.Decision==AmmoDecision.Unknown && SourceBackedTitleRetry(tile,readings,threshold,
            minimumOcrConfidence,presentation,preferences,cancellation) is { } retry)
        {
            foreach(var soft in new[]{(4,30),(8,50)})
            {
                cancellation.ThrowIfCancellationRequested();
                var label=PixelImage.PrepareSoftLabel(tile,soft.Item1,soft.Item2);
                string pass=$"soft-{soft.Item2}-scale-{soft.Item1}";
                if(label.Width>1 && NovelNativeInput(label,pass)) readings.Add(ReadNative(label,pass));
            }
            // These are real native reads. Retain single-pixel descenders and
            // try a word layout only after independent complete-calibre body
            // evidence. The normal two-native-reading sale gate is unchanged.
            foreach(var pass in new[]{(80,1,"mask-80-descender"),(110,1,"mask-110-descender"),
                (110,2,"mask-110-word"),(125,2,"mask-125-word"),(110,2,"mask-110-raw-line")})
            {
                cancellation.ThrowIfCancellationRequested();
                if(readings.Any(r=>r.Confidence>=minimumOcrConfidence && AmmoCatalog.Normalize(r.Text)!=retry.Code
                    && _catalog.Entries.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(r.Text)))) break;
                if(ExactNativeCount(readings,retry.Code,retry.RequiredConfidence,retry.RequireDistinctInputs)>=2) break;
                var label=PixelImage.PrepareLabel(tile,pass.Item1,pass.Item2);
                if(label.Width>1 && NovelNativeInput(label,pass.Item3)) readings.Add(ReadNative(label,pass.Item3));
            }
            nominal=Fuse(bounds,readings,features,threshold,minimumOcrConfidence,empty,presentation,
                preferences,glyphMargin);
        }
        // A new source image supplies body evidence, not a title template. Do
        // not require a successful initial title before trying antialiased OCR.
        // This only proposes readings: the normal identity/sale gates still run.
        var credibleNativeTitles=readings.Where(r=>IsNativeReading(r) && r.Confidence>=minimumOcrConfidence
                && _catalog.Entries.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(r.Text)))
            .GroupBy(r=>AmmoCatalog.Normalize(r.Text)).ToArray();
        if(nominal.Decision==AmmoDecision.Unknown && !empty && nominal.PlausibleAmmo
            && _maskedMatcher is not null && _trustedItems.Any(i=>!i.IsPack)
            && presentation=="loose-round" && bounds.Width/(double)Math.Max(1,bounds.Height) is >=.80 and <=1.25
            && credibleNativeTitles.Length<=1 && !credibleNativeTitles.Any(g=>g.Count()>=2))
        {
            foreach(var soft in new[]{(4,30),(8,50)})
            {
                cancellation.ThrowIfCancellationRequested();
                var label=PixelImage.PrepareSoftLabel(tile,soft.Item1,soft.Item2);
                string pass=$"soft-title-{soft.Item2}-scale-{soft.Item1}";
                if(label.Width>1 && NovelNativeInput(label,pass)) readings.Add(ReadNative(label,pass));
            }
            nominal=Fuse(bounds,readings,features,threshold,minimumOcrConfidence,empty,presentation,preferences,glyphMargin);
        }
        if(nominal.Decision==AmmoDecision.Unknown&&nominal.PlausibleAmmo&&presentation=="loose-round"&&_maskedMatcher is not null&&nominal.Candidates.Count>0)
        {
            var candidate=nominal.Candidates[0];
            var match=_maskedMatcher.Match(tile,candidate.Code,_trustedItems.Where(i=>!i.IsPack),cancellation);
            var parts=AmmoTitleParts.Locate(tile,candidate.Code);
            if(match is {Identified:true}&&parts is not null)
            {
                var letterReads=new List<OcrReading>();var digitReads=new List<OcrReading>();
                foreach(int scale in new[]{3,4,6,8})
                {
                    if(ExactNativeCount(readings,AmmoCatalog.Normalize(candidate.Code),minimumOcrConfidence,true)>=2)break;
                    var letters=ReadNative(AmmoTitleParts.Prepare(tile,parts.Value.Letters,scale),$"component-letters-{scale}-line");
                    var digits=ReadNative(AmmoTitleParts.Prepare(tile,parts.Value.Digits,scale),$"component-digits-{scale}-line");
                    if(letters.Text.Length!=candidate.Code.Count(char.IsAsciiLetter)||digits.Text.Length!=candidate.Code.Count(char.IsAsciiDigit)
                        ||!letters.Text.All(char.IsAsciiLetter)||!digits.Text.All(char.IsAsciiDigit))continue;
                    letterReads.Add(letters);digitReads.Add(digits);
                }
                // A complete numeric suffix is also a single word. Keep this
                // bounded layout fallback separate from the line input identity.
                var wordDigits=ReadNative(AmmoTitleParts.Prepare(tile,parts.Value.Digits,8),"component-digits-8-word");
                if(wordDigits.Text.Length==candidate.Code.Count(char.IsAsciiDigit)&&wordDigits.Text.All(char.IsAsciiDigit))digitReads.Add(wordDigits);
                // Preserve complete native runs, including conflicting numbers.
                // Pairing different sizes is valid only when two accepted full
                // titles share no prefix OR digit input (checked below).
                foreach(var letters in letterReads)foreach(var digits in digitReads)
                    readings.Add(new(letters.Text+digits.Text,Math.Min(letters.Confidence,digits.Confidence),"component-title",
                        letters.InputIdentity+"|"+digits.InputIdentity,Parts:[letters,digits]));
                nominal=Fuse(bounds,readings,features,threshold,minimumOcrConfidence,empty,presentation,preferences,glyphMargin);
            }
        }
        if(presentation=="sealed-pack") nominal=nominal with
        {
            Decision=AmmoDecision.Unknown,Code=null,Calibre=null,Penetration=null,Confidence=0,
            Reason="Packet requires an item-bound image, exact contained-round statistics and consistent title evidence"
        };
        var packet=TryPackIdentity(bounds,readings,features,nominal,threshold,minimumOcrConfidence,
            preferences,fontReading);
        if(packet is not null) return packet;
        var clipped=TryClippedCaption(tile,bounds,readings,nominal,threshold,minimumOcrConfidence,preferences,cancellation);
        if(clipped is not null)return clipped;
        var masked = TryMaskedIdentity(tile,bounds,readings,nominal,threshold,
            minimumOcrConfidence,presentation,preferences,glyphMargin,cancellation,fontReading,out var bodyEvidence);
        if(masked is not null) return masked;
        var lightingKeeper=TryLightingInvariantKeeper(bounds,readings,features,nominal,threshold,
            minimumOcrConfidence,presentation,preferences,fontReading);
        if(lightingKeeper is not null) return lightingKeeper;
        var specificKeeper=TrySpecificKeeper(bounds,readings,features,nominal,threshold,
            minimumOcrConfidence,presentation,preferences,fontReading);
        if(specificKeeper is not null) return specificKeeper;
        return TryAlignIcon(image, bounds, readings, features, nominal, threshold,
            minimumOcrConfidence, presentation, cancellation, preferences,
            labels.FirstOrDefault()?.Code, labels.FirstOrDefault()?.Score ?? 0, glyphMargin) with {BodyEvidence=bodyEvidence};
    }

    private SlotResult? TryClippedCaption(PixelImage tile,Rectangle bounds,IReadOnlyList<OcrReading> readings,
        SlotResult nominal,int threshold,double minimum,IEnumerable<AmmoPreference>? preferences,CancellationToken token)
    {
        if(_maskedMatcher is null||bounds.Width/(double)Math.Max(1,bounds.Height) is <.80 or >1.25)return null;
        var caption=PixelImage.PrepareLabel(tile,80);
        if(caption.Width-48<tile.Width*.80*6)return null;
        foreach(var group in readings.Where(r=>IsNativeReading(r)&&r.Confidence>=Math.Max(.85,minimum))
            .GroupBy(r=>AmmoCatalog.Normalize(r.Text)))
        {
            string prefix=group.Key;
            if(prefix.Length<7||!prefix.All(char.IsAsciiLetter)||ExactNativeCount(readings,prefix,Math.Max(.85,minimum),true)<2)continue;
            var entries=_catalog.Entries.Where(e=>e.CanonicalCalibreVerified&&!e.RequiresCalibreVerification&&!e.PenetrationDisputed
                &&AmmoCatalog.Normalize(e.Code).StartsWith(prefix,StringComparison.Ordinal)
                &&AmmoCatalog.Normalize(e.Code).Length-prefix.Length is 1 or 2&&AmmoCatalog.Normalize(e.Code).All(char.IsAsciiLetter)).ToArray();
            if(entries.Length!=1)continue;
            var entry=entries[0];string key=AmmoCatalog.Normalize(entry.Code);
            if(NonBallisticItems.IsExcluded(entry)||readings.Any(r=>r.Confidence>=minimum&&AmmoCatalog.Normalize(r.Text)!=key
                &&(_catalog.Entries.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(r.Text))
                    ||AmmoCatalog.Normalize(r.Text).StartsWith(prefix,StringComparison.Ordinal)&&AmmoCatalog.Normalize(r.Text).Length>prefix.Length)))continue;
            var match=_maskedMatcher.Match(tile,key,_trustedItems.Where(i=>!i.IsPack),token);
            if(match is not {Identified:true}||match.Calibre!=entry.Calibre||!_trustedItems.Any(i=>i.ItemId==match.ItemId&&i.Penetration==entry.Penetration))continue;
            var preference=AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,preferences);
            var decision=preference==AmmoPreferenceMode.Whitelist?AmmoDecision.Keep:preference==AmmoPreferenceMode.Blacklist?AmmoDecision.Sell:entry.Penetration>=threshold?AmmoDecision.Keep:AmmoDecision.Sell;
            return new(bounds,decision,entry.Code,entry.Calibre,entry.Penetration,match.Score,false,
                "Clipped alphabetic caption + two native readings + independently item-bound body",readings,nominal.Candidates,true,match);
        }
        return null;
    }

    private SlotResult? TryMaskedIdentity(PixelImage tile,Rectangle bounds,IReadOnlyList<OcrReading> readings,
        SlotResult nominal,int threshold,double minimumConfidence,string presentation,
        IEnumerable<AmmoPreference>? preferences,double glyphMargin,CancellationToken cancellation,FontReading? fontReading,
        out MaskedIconMatch? bodyEvidence)
    {
        bodyEvidence=null;
        var looseItems=_trustedItems.Where(i=>!i.IsPack).ToArray();
        if (_maskedMatcher is null || looseItems.Length==0 || presentation!="loose-round"
            || bounds.Width/(double)Math.Max(1,bounds.Height) is < .80 or > 1.25) return null;
        var knownCodes=looseItems.Select(i=>AmmoCatalog.Normalize(i.Code))
            .Concat(_catalog.Entries.Select(e=>AmmoCatalog.Normalize(e.Code))).ToHashSet(StringComparer.Ordinal);
        var labels=readings.Where(r=>r.Confidence>=minimumConfidence && knownCodes.Contains(AmmoCatalog.Normalize(r.Text)))
            .GroupBy(r=>AmmoCatalog.Normalize(r.Text)).ToArray();
        // A contradictory credible title is never resolved by finding a bullet
        // that happens to resemble the favoured dictionary proposal.
        if(labels.Length!=1) return null;
        string key=labels[0].Key;
        int nativeExact=ExactNativeCount(readings,key,minimumConfidence,false);
        bool glyphExact=glyphMargin>=.06 && readings.Any(r=>r.Pass=="glyph-dictionary"
            && r.Confidence>=.98 && AmmoCatalog.Normalize(r.Text)==key);
        bool fontExact=fontReading is {Score:>=.93,Margin:>=.06}
            && AmmoCatalog.Normalize(fontReading.Title)==key;
        if(nativeExact<2 && !glyphExact && !fontExact) return null;
        var match=_maskedMatcher.Match(tile,key,looseItems,cancellation);
        bodyEvidence=match;
        if(match is null) return null;
        bool nearExact=match.NearExactBody && ExactNativeCount(readings,key,Math.Max(.90,minimumConfidence),true)>=2;
        bool colourConfirmed=match.ColourCorroborated&&ExactNativeCount(readings,key,Math.Max(.85,minimumConfidence),true)>=2;
        if(!match.Identified && !nearExact&&!colourConfirmed) return null;
        var item=_trustedItems.Single(i=>i.ItemId==match.ItemId);
        var entry=_catalog.Entries.SingleOrDefault(e=>AmmoCatalog.Normalize(e.Code)==key && e.Calibre==match.Calibre);
        if(entry is null || entry.Penetration!=item.Penetration) return null;
        var preference=AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,preferences);
        if(NonBallisticItems.IsExcluded(entry))
            return new(bounds,AmmoDecision.Unknown,entry.Code,entry.Calibre,null,match.Score,false,
                "Independently identified support round; penetration recommendation does not apply",
                readings,nominal.Candidates,false,match);
        if(entry.PenetrationDisputed && preference==AmmoPreferenceMode.Default) return null;
        var decision=preference switch {
            AmmoPreferenceMode.Whitelist=>AmmoDecision.Keep,
            AmmoPreferenceMode.Blacklist=>AmmoDecision.Sell,
            _=>entry.Penetration>=threshold?AmmoDecision.Keep:AmmoDecision.Sell
        };
        // This translation-tolerant path requires repeated native title evidence
        // for SELL. Dictionary or composed-font evidence alone cannot sell.
        if(decision==AmmoDecision.Sell && nativeExact<2) return null;
        return new(bounds,decision,entry.Code,entry.Calibre,entry.PenetrationDisputed || !entry.PenetrationApplicable?null:entry.Penetration,
            match.Score,false,(colourConfirmed&&!match.Identified&&!nearExact?"Two native titles + matching texture and absolute-RGB calibre comparisons":match.Identified?"Exact title + independently item-bound bullet body"
                :"Two high-confidence native titles + near-exact independently item-bound bullet body")
                +$"; calibre margin {match.Margin:F3}",
            readings,nominal.Candidates,true,match);
    }

    private SlotResult? TrySpecificKeeper(Rectangle bounds,IReadOnlyList<OcrReading> readings,float[] features,
        SlotResult nominal,int threshold,double minimumConfidence,string presentation,
        IEnumerable<AmmoPreference>? preferences,FontReading? fontReading)
    {
        if(nominal.Decision!=AmmoDecision.Unknown || presentation!="loose-round"
            || bounds.Width/(double)Math.Max(1,bounds.Height) is < .80 or > 1.25) return null;
        // A missing own-item sprite may still permit a conservative KEEP when
        // its complete specific title identifies a corroborated canonical item
        // and the visible body independently resembles ammunition of its calibre.
        // This never authorizes SELL and never applies to a reused abbreviation.
        foreach(var entry in _catalog.Entries.Where(e=>e.PenetrationApplicable && e.CanonicalCalibreVerified && !e.RequiresCalibreVerification
            && !e.PenetrationDisputed && e.Penetration>=threshold))
        {
            string key=AmmoCatalog.Normalize(entry.Code);
            if(_catalog.Entries.Count(e=>AmmoCatalog.Normalize(e.Code)==key)!=1
                || _references.Any(r=>AmmoCatalog.Normalize(r.Code)==key && r.Calibre==entry.Calibre)) continue;
            if(AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,preferences)==AmmoPreferenceMode.Blacklist) continue;
            bool native=readings.Count(r=>IsNativeReading(r) && r.Confidence>=Math.Max(.88,minimumConfidence)
                && AmmoCatalog.Normalize(r.Text)==key)>=2;
            bool font=fontReading is {Score:>=.98,Margin:>=.10} && AmmoCatalog.Normalize(fontReading.Title)==key;
            if(!native && !font) continue;
            if(readings.Any(r=>r.Confidence>=minimumConfidence && AmmoCatalog.Normalize(r.Text)!=key
                && _catalog.Entries.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(r.Text)))) continue;
            double family=_references.Where(r=>r.Calibre==entry.Calibre && r.Presentation=="loose-round")
                .Select(r=>IconSimilarity(features,r.Features)).DefaultIfEmpty().Max();
            if(family<.94) continue;
            return new(bounds,AmmoDecision.Keep,entry.Code,entry.Calibre,entry.Penetration,
                Math.Min(family,font?fontReading!.Score:readings.Where(IsNativeReading).Max(r=>r.Confidence)),false,
                "Corroborated specific title + calibre ammunition appearance; missing own sprite permits KEEP only",
                readings,nominal.Candidates,true);
        }
        return null;
    }

    private static bool IsNativeReading(OcrReading reading)
        => reading.Pass is not ("glyph-dictionary" or "font-dictionary");

    private static int ExactNativeCount(IReadOnlyList<OcrReading> readings,string key,double minimum,bool distinctInputs)
    {
        var exact=readings.Where(r=>IsNativeReading(r) && r.Confidence>=(float)minimum && AmmoCatalog.Normalize(r.Text)==key).ToArray();
        if(exact.Any(r=>r.Parts is not null))
        {
            string[] Inputs(OcrReading r)=>r.Parts?.Select(p=>p.InputIdentity??"unrecorded input").ToArray()??[r.InputIdentity??"unrecorded input"];
            return exact.Any(a=>exact.Any(b=>!ReferenceEquals(a,b)&&!Inputs(a).Intersect(Inputs(b)).Any()))?2:Math.Min(1,exact.Length);
        }
        return distinctInputs?exact.Select(r=>r.InputIdentity??"unrecorded input").Distinct(StringComparer.Ordinal).Count():exact.Length;
    }

    private (string Code,double RequiredConfidence,bool RequireDistinctInputs)? SourceBackedTitleRetry(PixelImage tile,IReadOnlyList<OcrReading> readings,int threshold,
        double minimumConfidence,string presentation,IEnumerable<AmmoPreference>? preferences,CancellationToken cancellation)
    {
        if(_maskedMatcher is null || presentation!="loose-round") return null;
        var known=_catalog.Entries.Select(e=>AmmoCatalog.Normalize(e.Code)).ToHashSet(StringComparer.Ordinal);
        var titles=readings.Where(r=>r.Confidence>=minimumConfidence && known.Contains(AmmoCatalog.Normalize(r.Text)))
            .Select(r=>AmmoCatalog.Normalize(r.Text)).Distinct().ToArray();
        if(titles.Length!=1) return null;
        string key=titles[0];
        var items=_trustedItems.Where(i=>!i.IsPack).ToArray();
        var match=_maskedMatcher.Match(tile,key,items,cancellation);
        if(match is null || !match.Identified && !match.NearExactBody) return null;
        double requiredConfidence=match.Identified?minimumConfidence:Math.Max(.90,minimumConfidence);
        if(ExactNativeCount(readings,key,requiredConfidence,!match.Identified)>=2) return null;
        var item=items.Single(i=>i.ItemId==match.ItemId);
        var entry=_catalog.Entries.SingleOrDefault(e=>AmmoCatalog.Normalize(e.Code)==key && e.Calibre==match.Calibre);
        if(entry is null || !entry.PenetrationApplicable || entry.Penetration!=item.Penetration) return null;
        var preference=AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,preferences);
        if(match.Identified && (preference==AmmoPreferenceMode.Whitelist || preference==AmmoPreferenceMode.Default
            && (entry.PenetrationDisputed || entry.Penetration>=threshold))) return null;
        if(preference==AmmoPreferenceMode.Default && entry.PenetrationDisputed) return null;
        return (key,requiredConfidence,!match.Identified);
    }

    private bool NeedsExactTitleRetry(SlotResult result,IReadOnlyList<OcrReading> readings,int threshold,
        double minimumConfidence,string presentation,IEnumerable<AmmoPreference>? preferences,double glyphMargin)
    {
        if(result.Decision!=AmmoDecision.Unknown || presentation!="loose-round" || result.Candidates.Count==0
            || result.Reason!="SELL requires two exact confident readings and strong icon evidence") return false;
        var candidate=result.Candidates[0];
        var entry=_catalog.Entries.Single(e=>e.Code==candidate.Code && e.Calibre==candidate.Calibre);
        string key=AmmoCatalog.Normalize(entry.Code);
        if(!entry.CanonicalCalibreVerified || entry.RequiresCalibreVerification || entry.PenetrationDisputed
            || candidate.IconScore<.92 || glyphMargin<.06
            || !readings.Any(r=>r.Pass=="glyph-dictionary" && r.Confidence>=.98 && AmmoCatalog.Normalize(r.Text)==key)
            || readings.Any(r=>r.Confidence>=minimumConfidence && AmmoCatalog.Normalize(r.Text)!=key
                && _catalog.Entries.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(r.Text)))) return false;
        var preference=AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,preferences);
        if(preference==AmmoPreferenceMode.Whitelist || preference==AmmoPreferenceMode.Default && entry.Penetration>=threshold) return false;
        int native=readings.Count(r=>IsNativeReading(r) && r.Confidence>=minimumConfidence && AmmoCatalog.Normalize(r.Text)==key);
        return native==1;
    }

    private SlotResult? TryLightingInvariantKeeper(Rectangle bounds,IReadOnlyList<OcrReading> readings,
        float[] features,SlotResult nominal,int threshold,double minimumConfidence,string presentation,
        IEnumerable<AmmoPreference>? preferences,FontReading? fontReading)
    {
        if(nominal.Decision!=AmmoDecision.Unknown || presentation!="loose-round"
            || bounds.Width/(double)Math.Max(1,bounds.Height) is < .80 or > 1.25) return null;
        foreach(var entry in _catalog.Entries.Where(e=>e.PenetrationApplicable && e.CanonicalCalibreVerified && !e.RequiresCalibreVerification
            && !e.PenetrationDisputed && e.Penetration>=threshold))
        {
            string key=AmmoCatalog.Normalize(entry.Code);
            if(AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,preferences)==AmmoPreferenceMode.Blacklist) continue;
            bool native=readings.Count(r=>IsNativeReading(r) && r.Confidence>=Math.Max(.88,minimumConfidence)
                && AmmoCatalog.Normalize(r.Text)==key)>=2;
            bool font=fontReading is {Score:>=.98,Margin:>=.10} && AmmoCatalog.Normalize(fontReading.Title)==key;
            if(!native && !font || readings.Any(r=>r.Confidence>=minimumConfidence
                && AmmoCatalog.Normalize(r.Text)!=key && _catalog.Entries.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(r.Text)))) continue;
            var own=_references.Where(r=>r.Presentation==presentation && r.Calibre==entry.Calibre
                && AmmoCatalog.Normalize(r.Code)==key).ToArray();
            double score=own.Select(r=>LightingInvariantSimilarity(features,r.Features)).DefaultIfEmpty().Max();
            if(score<.985) continue;
            if(_references.Any(r=>r.Presentation==presentation && r.Calibre!=entry.Calibre
                && LightingInvariantSimilarity(features,r.Features)>score+.01)) continue;
            return new(bounds,AmmoDecision.Keep,entry.Code,entry.Calibre,entry.Penetration,score,false,
                "Corroborated specific title + own bullet shape under changed lighting; KEEP only",
                readings,nominal.Candidates,true);
        }
        return null;
    }

    // A uniform gain changes brightness, not item identity. Background median
    // subtraction is already part of IconFeatures. Preserve RGB/tip information
    // by fitting one gain for the entire vector, never a gain per colour channel.
    // This is a conservative KEEP-only fallback; SELL retains the original gates.
    public static double LightingInvariantSimilarity(float[] observed,float[] reference)
    {
        if(observed.Length!=FeatureLength || reference.Length!=FeatureLength) return 0;
        double dot=0,aa=0,bb=0;
        for(int i=0;i<FeatureLength;i++)
        {
            if(!float.IsFinite(observed[i]) || !float.IsFinite(reference[i])) return 0;
            dot+=observed[i]*reference[i]; aa+=observed[i]*observed[i]; bb+=reference[i]*reference[i];
        }
        if(aa/FeatureLength<.0025 || bb/FeatureLength<.0025) return 0;
        double gain=dot/bb;
        // Allow byte rounding around a half-brightness screenshot.
        return gain is < .48 or > 1.8 ? 0 : Math.Clamp(dot/Math.Sqrt(aa*bb),0,1);
    }

    private SlotResult TryAlignIcon(PixelImage image, Rectangle bounds, IReadOnlyList<OcrReading> readings,
        float[] nominalFeatures, SlotResult nominal, int threshold, double minimumOcrConfidence,
        string presentation, CancellationToken cancellation, IEnumerable<AmmoPreference>? preferences,
        string? glyphCode, double glyphConfidence, double glyphMargin)
    {
        // Grid borders can differ by one physical pixel between an isolated
        // inventory item and an ammo-box tile. Retry only the icon crop; keep
        // the observed text, references, classification gates and overlay bounds.
        if (nominal.Decision != AmmoDecision.Unknown || nominal.Empty || !nominal.PlausibleAmmo
            || presentation != "loose-round" || bounds.Width / (double)Math.Max(1, bounds.Height) is < .80 or > 1.25
            || nominal.Reason is not ("Icon does not verify text hypothesis"
                or "Icon strongly contradicts the text identity" or "Candidate margin too small"
                or "SELL requires two exact confident readings and strong icon evidence")
            || nominal.Candidates.Count == 0) return nominal;

        var best = nominal.Candidates[0];
        string key = AmmoCatalog.Normalize(best.Code);
        if (key.Length <= 2 || key is "AP" or "FMJ" or "PS" or "PP" or "SP" or "BT" or "BP"
            || _catalog.Entries.Count(e => AmmoCatalog.Normalize(e.Code) == key) != 1) return nominal;
        var exactReadings = readings.Where(r => IsNativeReading(r)
            && r.Confidence >= minimumOcrConfidence).ToArray();
        bool nativeAgreement = exactReadings.Count(r => AmmoCatalog.Normalize(r.Text) == key) >= 2;
        // Nominal fusion already accepts a separated dictionary glyph identity
        // with a matching icon for KEEP. Preserve that confidence policy when
        // a one-pixel border error spoils the icon crop, with stricter glyph
        // confidence/margin and a high aligned icon score. This path can never
        // authorize SELL, even for a verified reference or explicit blacklist.
        bool glyphKeepEvidence = glyphCode == key && glyphConfidence >= .98 && glyphMargin >= .06;
        if (!nativeAgreement && !glyphKeepEvidence) return nominal;
        // A second credible canonical name, including dictionary glyph OCR,
        // must not be reconciled by moving the bullet crop until it matches.
        if (readings.Any(r => r.Confidence >= minimumOcrConfidence
            && AmmoCatalog.Normalize(r.Text) != key
            && _catalog.Entries.Any(e => AmmoCatalog.Normalize(e.Code) == AmmoCatalog.Normalize(r.Text)))) return nominal;

        var itemReferences = _references.Where(r => AmmoCatalog.Normalize(r.Code) == key
            && r.Calibre == best.Calibre && r.Presentation == presentation).ToArray();
        if (itemReferences.Length == 0) return nominal;
        var aligned = IconAlignment.Find(image, bounds, nominalFeatures, itemReferences, cancellation);
        if (aligned.Score < IconAlignment.MinimumScore
            || aligned.Score - aligned.NominalScore < IconAlignment.MinimumImprovement) return nominal;
        var refined = Fuse(bounds, readings, aligned.Features, threshold, minimumOcrConfidence,
            false, presentation, preferences, glyphMargin);
        if (refined.Decision == AmmoDecision.Unknown || !nativeAgreement && refined.Decision != AmmoDecision.Keep
            || AmmoCatalog.Normalize(refined.Code ?? "") != key
            || refined.Calibre != best.Calibre) return nominal;
        return refined with { Reason = refined.Reason
            + $"; icon crop aligned within 1px [{aligned.Bounds.X},{aligned.Bounds.Y},{aligned.Bounds.Width},{aligned.Bounds.Height}]"
            + FormattableString.Invariant($" ({aligned.NominalScore:F4} -> {aligned.Score:F4})")
            + (!nativeAgreement ? "; strong separated dictionary glyph confirms KEEP only" : "") };
    }

    public SlotResult Fuse(Rectangle bounds, IReadOnlyList<OcrReading> readings,
        float[] features, int threshold, double minimumOcrConfidence = .68, bool empty = false,
        string presentation = "loose-round", IEnumerable<AmmoPreference>? preferences = null, double glyphMargin = 0)
    {
        if (features.Length != FeatureLength || features.Any(f => !float.IsFinite(f)))
            throw new ArgumentException("Invalid icon descriptor", nameof(features));
        if(!empty && NonBallisticItems.StrongIgnoredLabel(readings,_catalog.Entries,minimumOcrConfidence) is not null)
            return new(bounds,AmmoDecision.Unknown,null,null,null,0,false,
                "Ignored item: confirmed grenade, flare or support label",readings,[],false);
        var candidates = _catalog.Entries.Select(entry =>
        {
            string code = AmmoCatalog.Normalize(entry.Code);
            var rs = _references.Where(r => AmmoCatalog.Normalize(r.Code) == code && r.Calibre == entry.Calibre
                && r.Presentation == presentation).ToArray();
            var iconMatches = rs.Select(r => (Reference: r, Score: IconSimilarity(features, r.Features)))
                .OrderByDescending(r => r.Score).ToArray();
            var icon = iconMatches.FirstOrDefault();
            // A provisional exact self-match must not hide a nearly matching
            // independent same-item reference. Verification still needs strong
            // agreement and remains subject to cross-calibre contradiction.
            bool verifiedIcon = iconMatches.Any(match => match.Reference.CalibreVerified
                && match.Score >= .92 && icon.Score - match.Score <= .015
                && (match.Reference.CalibreAlternativeIds is null || icon.Score>=.97)
                && VerifiedScopeMatches(match.Reference,code));
            double text = readings.Select(r => TextSimilarity(AmmoCatalog.Normalize(r.Text), code)
                * (.75 + .25 * Math.Clamp(r.Confidence, 0, 1))).DefaultIfEmpty().Max();
            // Taking the best OCR rendering is hypothesis generation, not
            // independent evidence: agreement count is checked below separately.
            return new Candidate(entry.Code, entry.Calibre, text, icon.Score,
                .55 * text + .45 * icon.Score, verifiedIcon);
        }).OrderByDescending(c => c.Score).ToArray();
        candidates = candidates.Select(c => c with { CalibreVerified = c.CalibreVerified
            && !candidates.Any(other => other.Calibre != c.Calibre && other.IconScore > c.IconScore + .02) }).ToArray();
        bool plausible = !empty && IsPlausibleAmmo(bounds, readings, candidates);
        SlotResult Unknown(string why) => new(bounds, AmmoDecision.Unknown, null, null, null, 0,
            empty, why, readings, candidates.Take(5).ToArray(), plausible);
        if (empty) return Unknown("No label or ammunition icon");
        if (!plausible) return Unknown("No credible ammunition label or matching ammunition icon");
        double aspect = bounds.Width / (double)Math.Max(1, bounds.Height);
        if (presentation == "loose-round" && aspect is < .80 or > 1.25)
            return Unknown("Loose-round reference cannot verify this item geometry");
        var repeatedExactLabel = readings.Where(r => IsNativeReading(r)
                && r.Confidence >= minimumOcrConfidence)
            .GroupBy(r => AmmoCatalog.Normalize(r.Text)).FirstOrDefault(g => g.Count() >= 2
                && _catalog.Entries.Count(e => AmmoCatalog.Normalize(e.Code) == g.Key) == 1);
        if (repeatedExactLabel is not null)
        {
            var labelledEntry = _catalog.Entries.Single(e => AmmoCatalog.Normalize(e.Code) == repeatedExactLabel.Key);
            if (!_references.Any(r => AmmoCatalog.Normalize(r.Code) == repeatedExactLabel.Key
                && r.Calibre == labelledEntry.Calibre && r.Presentation == presentation))
                return Unknown($"Label {labelledEntry.Code} read; item-specific {presentation} icon reference missing");
        }
        if (candidates.Length == 0) return Unknown("Empty catalog");
        Candidate best = candidates[0];
        var entry = _catalog.Entries.Single(e => e.Code == best.Code && e.Calibre == best.Calibre);
        string key = AmmoCatalog.Normalize(best.Code);
        int exact = readings.Count(r => AmmoCatalog.Normalize(r.Text) == key && r.Confidence >= minimumOcrConfidence);
        int support = readings.Count(r => TextSimilarity(AmmoCatalog.Normalize(r.Text), key) >= .80 && r.Confidence >= .35);
        bool ambiguous = entry.RequiresCalibreVerification || key.Length <= 2
            || _catalog.Entries.Count(e => AmmoCatalog.Normalize(e.Code) == key) > 1
            || key is "AP" or "FMJ" or "PS" or "PP" or "SP" or "BT" or "BP";
        if (ambiguous && !best.CalibreVerified) return Unknown("Short/reused label: independently verified calibre required");
        if (best.TextScore < .79 || support < 2 && exact == 0)
            return Unknown("Insufficient OCR evidence");
        if (best.IconScore < .92) return Unknown("Icon does not verify text hypothesis");
        // Same-calibre bullets can share nearly identical sprites. A competing
        // sprite with an incompatible name (M993 versus clearly read M80) must
        // not defeat the combined evidence. Keep the veto for other calibres
        // and for similar names that remain credible OCR alternatives.
        if (candidates.Any(c => c.IconScore > best.IconScore + .02
            && (c.Calibre != best.Calibre || c.TextScore >= .79)))
            return Unknown("Icon strongly contradicts the text identity");
        if (best.Score < .87 || candidates.Length > 1 && best.Score - candidates[1].Score < .045)
            return Unknown("Candidate margin too small");
        if(readings.Any(r=>r.Confidence>=minimumOcrConfidence && AmmoCatalog.Normalize(r.Text)!=key
            && _catalog.Entries.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(r.Text))))
            return Unknown("Confident canonical names disagree");
        // Selling requires exact native evidence or a strongly separated
        // canonical glyph identity, together with strong same-item icon evidence.
        var preference = AmmoPreferenceRules.Resolve(entry.Code, entry.Calibre, preferences);
        if(NonBallisticItems.IsExcluded(entry))
            return new(bounds,AmmoDecision.Unknown,entry.Code,entry.Calibre,null,best.Score,false,
                "Penetration recommendations do not apply to this flare, explosive or support round",
                readings,candidates.Take(5).ToArray(),false);
        // Preferences cannot supply a missing icon, calibre or OCR identity.
        // A user preference may bypass disputed penetration data; never expose
        // the disputed number as if the preference had verified it.
        int? penetration = entry.PenetrationDisputed || !entry.PenetrationApplicable ? null : entry.Penetration;
        if (preference == AmmoPreferenceMode.Default && entry.PenetrationDisputed)
            return Unknown("Penetration value disputed; current-source verification required before KEEP/SELL");
        var decision = preference switch {
            AmmoPreferenceMode.Whitelist => AmmoDecision.Keep,
            AmmoPreferenceMode.Blacklist => AmmoDecision.Sell,
            _ => entry.Penetration >= threshold ? AmmoDecision.Keep : AmmoDecision.Sell
        };
        // Canonical identity comes from independently corroborated item ID,
        // full name and calibre, not uniqueness in the partial starter table.
        // Shared names still require independently verified visual calibre.
        bool canonicalIdentity = entry.CanonicalCalibreVerified && !ambiguous;
        if (decision == AmmoDecision.Sell && !best.CalibreVerified && !canonicalIdentity)
            return Unknown("SELL requires an independently verified identity/calibre reference");
        int exactTesseract=ExactNativeCount(readings,key,minimumOcrConfidence,false);
        bool strongCanonicalGlyph = canonicalIdentity && glyphMargin >= .06
            && readings.Any(r => r.Pass == "glyph-dictionary" && r.Confidence >= .98
                && AmmoCatalog.Normalize(r.Text) == key);
        bool conflictingIdentity = readings.Any(r => r.Confidence >= minimumOcrConfidence
            && AmmoCatalog.Normalize(r.Text) != key
            && _catalog.Entries.Any(e => AmmoCatalog.Normalize(e.Code) == AmmoCatalog.Normalize(r.Text)));
        if (decision == AmmoDecision.Sell && conflictingIdentity)
            return Unknown("Confident canonical names disagree; SELL requires consistent identity evidence");
        if (decision == AmmoDecision.Sell && (exactTesseract < 2 && !strongCanonicalGlyph || best.IconScore < .97))
            return Unknown("SELL requires two exact confident readings and strong icon evidence");
        string preferenceReason = preference switch {
            AmmoPreferenceMode.Whitelist => "; whitelisted identity",
            AmmoPreferenceMode.Blacklist => "; blacklisted identity",
            _ => ""
        };
        return new(bounds, decision, entry.Code, entry.Calibre, penetration,
            best.Score, false, "OCR + icon agreement" + (best.CalibreVerified ? "; verified calibre icon"
                : canonicalIdentity ? "; independently corroborated canonical identity" : "; unique catalog label, provisional reference")
                + (decision == AmmoDecision.Sell && exactTesseract < 2 ? "; strong separated canonical glyph" : "")
                + preferenceReason + (entry.PenetrationDisputed ? "; penetration data disputed" : ""),
            readings, candidates.Take(5).ToArray());
    }

    private bool VerifiedScopeMatches(IconReference reference,string code)
    {
        var looseItems=_trustedItems.Where(i=>!i.IsPack).ToArray();
        if(looseItems.Length==0) return true;
        var alternatives=looseItems.Where(i=>AmmoCatalog.Normalize(i.Code)==code).ToArray();
        if(alternatives.Length==0) return false;
        if(reference.CalibreAlternativeIds is {Length:>0})
            return alternatives.All(i=>reference.CalibreAlternativeIds.Contains(i.ItemId,StringComparer.Ordinal));
        // Fresh metadata can introduce another calibre with the same title.
        // A single downloaded sprite cannot prove that the absent alternative
        // differs. Require item-bound profiles for the full current title group.
        return alternatives.All(item=>_references.Any(r=>r.CalibreVerified && r.ItemId==item.ItemId
            && r.Calibre==item.Calibre && AmmoCatalog.Normalize(r.Code)==code));
    }

    private SlotResult? TryPackIdentity(Rectangle bounds,IReadOnlyList<OcrReading> readings,
        float[] features,SlotResult nominal,int threshold,double minimumConfidence,
        IEnumerable<AmmoPreference>? preferences,FontReading? fontReading)
    {
        double aspect=bounds.Width/(double)Math.Max(1,bounds.Height);
        if(aspect is < .80 or > 2.25) return null;
        var packs=_trustedItems.Where(i=>i.IsPack && i.Height==1
            && (i.Width==2 ? aspect>=1.65 : aspect<=1.25)).ToArray();
        var codes=packs.Select(i=>AmmoCatalog.Normalize(i.Code)).ToHashSet(StringComparer.Ordinal);
        var labels=readings.Where(r=>r.Confidence>=minimumConfidence && codes.Contains(AmmoCatalog.Normalize(r.Text)))
            .Select(r=>AmmoCatalog.Normalize(r.Text)).Distinct().ToArray();
        if(labels.Length!=1) return null;
        string key=labels[0];
        if(readings.Any(r=>r.Confidence>=minimumConfidence && AmmoCatalog.Normalize(r.Text)!=key
            && _catalog.Entries.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(r.Text)))) return null;
        int native=readings.Count(r=>IsNativeReading(r) && r.Confidence>=Math.Max(.88,minimumConfidence)
            && AmmoCatalog.Normalize(r.Text)==key);
        bool font=fontReading is {Score:>=.98,Margin:>=.10} && AmmoCatalog.Normalize(fontReading.Title)==key;
        if(native<2 && !font) return null;
        var alternatives=packs.Where(i=>AmmoCatalog.Normalize(i.Code)==key).ToArray();
        // A generic grey box or a short title cannot supply its own calibre.
        // Every alternative packet of this title/geometry needs an exact-ID image.
        var profiles=alternatives.Select(item=>new
        {
            Item=item,
            References=_references.Where(r=>r.Presentation=="sealed-pack" && r.CalibreVerified
                && r.ItemId==item.ItemId && r.Calibre==item.Calibre && AmmoCatalog.Normalize(r.Code)==key).ToArray()
        }).ToArray();
        if(profiles.Length==0 || profiles.Any(p=>p.References.Length==0)) return null;
        var matches=profiles.Select(p=>new {p.Item,Score=p.References.Max(r=>IconSimilarity(features,r.Features))})
            .OrderByDescending(p=>p.Score).ToArray();
        var best=matches[0];
        if(best.Score<.97 || matches.Any(m=>m.Item.ContentsAmmoItemId!=best.Item.ContentsAmmoItemId
            && best.Score-m.Score<.10)) return null;
        // A square loose-round match already accepted by the stricter evidence
        // path must not be re-labelled as a packet.
        if(nominal.Decision!=AmmoDecision.Unknown) return null;
        var entry=_catalog.Entries.SingleOrDefault(e=>AmmoCatalog.Normalize(e.Code)==key && e.Calibre==best.Item.Calibre);
        if(entry is null || !entry.PenetrationDisputed && entry.Penetration!=best.Item.Penetration) return null;
        var preference=AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,preferences);
        if(NonBallisticItems.IsExcluded(entry)) return null;
        if(entry.PenetrationDisputed && preference==AmmoPreferenceMode.Default) return null;
        var decision=preference switch {
            AmmoPreferenceMode.Whitelist=>AmmoDecision.Keep,
            AmmoPreferenceMode.Blacklist=>AmmoDecision.Sell,
            _=>entry.Penetration>=threshold?AmmoDecision.Keep:AmmoDecision.Sell
        };
        if(decision==AmmoDecision.Sell && native<2) return null;
        return new(bounds,decision,entry.Code,entry.Calibre,entry.PenetrationDisputed || !entry.PenetrationApplicable?null:entry.Penetration,
            best.Score,false,$"Packet title + item-bound packet image family; contained round {best.Item.ContentsAmmoItemId}",
            readings,nominal.Candidates,true);
    }

    private bool IsPlausibleAmmo(Rectangle bounds, IReadOnlyList<OcrReading> readings, Candidate[] candidates)
    {
        // Loose rounds and the visible sealed packs occupy one row. Taller
        // equipment must not appear orange because OCR resembles an ammo code.
        if (bounds.Height > bounds.Width * 1.4) return false;
        // These additional visible labels were transcribed from the user's
        // screenshots. They indicate ammunition plausibility only, never an
        // asserted calibre, penetration or sale recommendation.
        var visibleOnly = new HashSet<string>(StringComparer.Ordinal) { "L191", "SB193", "HYDRASHO", "TT995" };
        var codes = _catalog.Entries.Select(e => AmmoCatalog.Normalize(e.Code)).ToHashSet(StringComparer.Ordinal);
        foreach (var reading in readings.Where(r => r.Confidence >= .35))
        {
            string key = AmmoCatalog.Normalize(reading.Text);
            if (key.Length > 0 && (codes.Contains(key) || visibleOnly.Contains(key))) return true;
            if (candidates.Any(c => c.TextScore >= .80 && c.IconScore >= .70)) return true;
        }
        // A strong round-shaped match can expose an unreadable round in orange,
        // but tall magazines/equipment cannot become ammunition by stretching.
        double aspect = bounds.Width / (double)Math.Max(1, bounds.Height);
        return aspect is >= .80 and <= 1.25 && candidates.Any(c => c.IconScore >= .88);
    }

    public static double TextSimilarity(string observed, string expected)
    {
        if (observed.Length == 0 || expected.Length == 0) return 0;
        if (observed == expected) return 1;
        // Do not fuzzy-expand short names, or turn one variant into another
        // canonical round (M855/M856, PS12/PS12B).
        if (expected.Length <= 2 || observed.Length < 3) return 0;
        var d = new double[observed.Length + 1, expected.Length + 1];
        for (int i = 0; i <= observed.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= expected.Length; j++) d[0, j] = j;
        for (int i = 1; i <= observed.Length; i++)
            for (int j = 1; j <= expected.Length; j++)
            {
                char a = observed[i - 1], b = expected[j - 1];
                double cost = a == b ? 0 : "0O 1IL 5S 8B 2Z".Split(' ').Any(g => g.Contains(a) && g.Contains(b)) ? .3 : 1;
                d[i, j] = Math.Min(d[i - 1, j] + 1, Math.Min(d[i, j - 1] + 1, d[i - 1, j - 1] + cost));
            }
        return Math.Max(0, 1 - d[observed.Length, expected.Length] / Math.Max(observed.Length, expected.Length));
    }

    public static float[] IconFeatures(PixelImage tile)
    {
        // Exclude title and stack count. Normalized spatial colour residuals
        // retain projectile/case shape and tip colours, not text or position.
        int y = (int)Math.Round(tile.Height * .27), bottom = (int)Math.Round(tile.Height * .82);
        var icon = tile.Crop(new Rectangle(2, y, tile.Width - 4, bottom - y)).Resize(32, 24);
        var medians = new float[3];
        for (int c = 0; c < 3; c++)
        {
            var values = Enumerable.Range(0, 32 * 24).Select(i => icon.Rgb[i * 3 + c]).Order().ToArray();
            medians[c] = values[values.Length / 2];
        }
        return Enumerable.Range(0, FeatureLength).Select(i => (icon.Rgb[i] - medians[i % 3]) / 128f).ToArray();
    }

    public static float[] GlyphFeatures(PixelImage tile)
    {
        // Preserve the original word-descriptor geometry. Native OCR uses the
        // improved two-pixel stem band; archived word templates use three.
        var label = PixelImage.PrepareLabel(tile, 80, minimumRowPixels:3);
        if (label.Width <= 1) return new float[96 * 24];
        // PrepareLabel pads the tight glyph band by 24 pixels on each edge.
        var glyph = label.Crop(new Rectangle(24, 24, label.Width - 48, label.Height - 48)).Resize(96, 24);
        return Enumerable.Range(0, 96 * 24).Select(i => 1 - glyph.Rgb[i * 3] / 255f).ToArray();
    }
    public static double GlyphSimilarity(float[] a, float[] b)
    {
        double dot = 0, aa = 0, bb = 0;
        for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; }
        return aa < .01 || bb < .01 ? 0 : Math.Clamp(dot / Math.Sqrt(aa * bb), 0, 1);
    }

    public static double IconSimilarity(float[] a, float[] b)
    {
        double dot = 0, aa = 0, bb = 0, mse = 0;
        for (int i = 0; i < FeatureLength; i++) { dot += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; mse += (a[i] - b[i]) * (a[i] - b[i]); }
        if (aa < .01 || bb < .01) return 0;
        return Math.Clamp(.7 * dot / Math.Sqrt(aa * bb) + .3 * Math.Exp(-12 * mse / FeatureLength), 0, 1);
    }
}
